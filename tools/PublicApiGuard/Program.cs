using System.Reflection;
using OmniEurope.Mail;

// Writes the public surface of the OmniEurope.Mail library this build references (public and protected types and
// members, one signature per line, ordinal order) and compares it with the baseline, or rewrites it with --update.
var arguments = args.ToHashSet(StringComparer.OrdinalIgnoreCase);
var baselineOption = Array.FindIndex(args, value => value.Equals("--baseline", StringComparison.OrdinalIgnoreCase));
if (baselineOption < 0 || baselineOption + 1 >= args.Length)
{
    Console.Error.WriteLine("Usage: PublicApiGuard --baseline <path> [--update]");
    return 2;
}

var baseline = Path.GetFullPath(args[baselineOption + 1]);
ApiSurfaceExtractor.RunSelfTest();
var signatures = ApiSurfaceExtractor.Extract(typeof(EmailMessage).Assembly.GetTypes().Where(ApiSurfaceExtractor.IsApiType));
if (arguments.Contains("--update"))
{
    WriteBaselineAtomically(baseline, signatures);
    Console.WriteLine($"Public API baseline updated: {signatures.Count} signatures.");
    return 0;
}

if (!File.Exists(baseline))
{
    Console.Error.WriteLine($"Public API baseline is missing: {baseline}");
    return 1;
}

var expected = File.ReadAllLines(baseline);
var canonicalExpected = expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
if (!expected.SequenceEqual(canonicalExpected, StringComparer.Ordinal))
{
    Console.Error.WriteLine("Public API baseline must be sorted and contain unique signatures.");
    return 1;
}

if (!expected.SequenceEqual(signatures, StringComparer.Ordinal))
{
    Console.Error.WriteLine("Public API differs from the baseline (- removed, + added):");
    foreach (var signature in expected.Except(signatures, StringComparer.Ordinal)) Console.Error.WriteLine($"- {signature}");
    foreach (var signature in signatures.Except(expected, StringComparer.Ordinal)) Console.Error.WriteLine($"+ {signature}");
    Console.Error.WriteLine("If the change is intended, run scripts/public-api.ps1 -Update and commit docs/public-api.txt.");
    return 1;
}

Console.WriteLine($"Public API baseline passed: {signatures.Count} signatures.");
return 0;

static void WriteBaselineAtomically(string path, IReadOnlyList<string> signatures)
{
    var directory = Path.GetDirectoryName(path)!;
    Directory.CreateDirectory(directory);
    var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
    try
    {
        File.WriteAllText(temporary, string.Concat(signatures.Select(signature => signature + "\n")), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var written = File.ReadAllLines(temporary);
        if (!written.SequenceEqual(signatures, StringComparer.Ordinal))
        {
            throw new IOException("The temporary public API baseline failed verification.");
        }

        File.Move(temporary, path, overwrite: true);
    }
    finally
    {
        if (File.Exists(temporary)) File.Delete(temporary);
    }
}

internal static class ApiSurfaceExtractor
{
    private const BindingFlags ApiDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private static readonly NullabilityInfoContext Nullability = new();

    internal static bool IsApiType(Type type)
    {
        if (!(type.IsPublic || type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamORAssem)) return false;
        return type.DeclaringType is null || IsApiType(type.DeclaringType);
    }

    internal static IReadOnlyList<string> Extract(IEnumerable<Type> types)
    {
        var signatures = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in types.OrderBy(candidate => TypeName(candidate), StringComparer.Ordinal))
        {
            AddType(signatures, type);
        }

        return signatures.ToArray();
    }

    private static void AddType(ISet<string> signatures, Type type)
    {
        var typeName = TypeName(type);
        var kind = TypeKind(type);
        var inheritance = Inheritance(type, kind);
        signatures.Add($"type {Access(type)} {typeName} [{kind}{TypeModifiers(type)}]{Constraints(type.GetGenericArguments())}{(inheritance.Count == 0 ? string.Empty : " : " + string.Join(", ", inheritance))}");

        foreach (var constructor in type.GetConstructors(ApiDeclared).Where(IsApiMember).OrderBy(MemberKey, StringComparer.Ordinal))
        {
            signatures.Add($"ctor {Access(constructor)} {typeName}({Parameters(constructor.GetParameters())})");
        }

        foreach (var property in type.GetProperties(ApiDeclared).Where(IsApiProperty).OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            signatures.Add(PropertySignature(typeName, property));
        }

        foreach (var field in type.GetFields(ApiDeclared).Where(field => !field.IsSpecialName && IsApiMember(field)).OrderBy(field => field.Name, StringComparer.Ordinal))
        {
            signatures.Add(FieldSignature(typeName, field));
        }

        foreach (var @event in type.GetEvents(ApiDeclared).Where(IsApiEvent).OrderBy(value => value.Name, StringComparer.Ordinal))
        {
            var accessor = @event.AddMethod ?? @event.RemoveMethod!;
            signatures.Add($"event {Access(accessor)}{MemberModifiers(accessor)} {typeName}.{@event.Name} : {TypeName(@event.EventHandlerType!, Nullability.Create(@event), NullableFlags.For(@event, @event))}");
        }

        foreach (var method in type.GetMethods(ApiDeclared).Where(IsApiMethod).OrderBy(MemberKey, StringComparer.Ordinal))
        {
            signatures.Add(MethodSignature(typeName, method));
        }
    }

    private static string TypeKind(Type type)
    {
        if (type.IsInterface) return "interface";
        if (type.IsEnum) return "enum";
        if (typeof(MulticastDelegate).IsAssignableFrom(type.BaseType)) return "delegate";
        if (type.IsValueType) return "struct";
        if (type.IsAbstract && type.IsSealed) return "static-class";
        return type.IsClass ? "class" : "type";
    }

    private static List<string> Inheritance(Type type, string kind)
    {
        var inheritance = new List<string>();
        if (type.BaseType is not null && type.BaseType != typeof(object) && !type.IsEnum && kind != "delegate")
        {
            inheritance.Add(TypeName(type.BaseType));
        }
        inheritance.AddRange(type.GetInterfaces().Select(candidate => TypeName(candidate)).Order(StringComparer.Ordinal));
        if (type.IsEnum)
        {
            inheritance.Add(TypeName(Enum.GetUnderlyingType(type)));
        }

        return inheritance;
    }

    private static string PropertySignature(string typeName, PropertyInfo property)
    {
        var accessors = new[]
            {
                IsApiMember(property.GetMethod) ? $"get({Access(property.GetMethod!)})" : null,
                IsApiMember(property.SetMethod) ? $"{(IsInitOnly(property.SetMethod!) ? "init" : "set")}({Access(property.SetMethod!)})" : null
            }
            .Where(value => value is not null);
        var index = property.GetIndexParameters();
        var required = property.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.RequiredMemberAttribute") ? " required" : string.Empty;
        var propertyType = TypeName(property.PropertyType, Nullability.Create(property), NullableFlags.For(property, property));
        return $"property {Access(property)}{MemberModifiers(property.GetMethod ?? property.SetMethod!)}{required} {typeName}.{property.Name}{(index.Length == 0 ? string.Empty : "[" + Parameters(index) + "]")} : {propertyType} {{{string.Join(';', accessors)}}}";
    }

    private static string FieldSignature(string typeName, FieldInfo field)
    {
        var modifier = field.IsLiteral ? $" const = {DefaultValue(field.GetRawConstantValue(), field.FieldType)}" : field.IsInitOnly ? " readonly" : string.Empty;
        return $"field {Access(field)}{(field.IsStatic ? " static" : string.Empty)} {typeName}.{field.Name} : {TypeName(field.FieldType, Nullability.Create(field), NullableFlags.For(field, field))}{modifier}";
    }

    // Accessors and event methods are listed through their member; operators are kept.
    private static bool IsApiMethod(MethodInfo method) =>
        IsApiMember(method) && (!method.IsSpecialName || method.Name.StartsWith("op_", StringComparison.Ordinal));

    private static string MethodSignature(string typeName, MethodInfo method)
    {
        var genericArguments = method.IsGenericMethodDefinition ? method.GetGenericArguments() : [];
        return $"method {Access(method)}{MemberModifiers(method)} {typeName}.{method.Name}{GenericList(genericArguments)}({Parameters(method.GetParameters())}) : {TypeName(method.ReturnType, Nullability.Create(method.ReturnParameter), NullableFlags.For(method.ReturnParameter))}{Constraints(genericArguments)}";
    }

    private static string Parameters(IEnumerable<ParameterInfo> parameters) => string.Join(", ", parameters.Select(parameter =>
    {
        var modifier = parameter.IsOut ? "out " : parameter.IsIn && parameter.ParameterType.IsByRef ? "in " : parameter.ParameterType.IsByRef ? "ref " : parameter.GetCustomAttribute<ParamArrayAttribute>() is null ? string.Empty : "params ";
        var type = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
        var optional = parameter.HasDefaultValue ? $" = {DefaultValue(parameter.DefaultValue, type)}" : string.Empty;
        return $"{modifier}{TypeName(type, Nullability.Create(parameter), NullableFlags.For(parameter))} {parameter.Name}{optional}";
    }));

    // A value type parameter declared "= default" has a null DefaultValue: C# writes it "default", never "null".
    private static string DefaultValue(object? value, Type type) => value switch
    {
        null when type.IsValueType && Nullable.GetUnderlyingType(type) is null => "default",
        null => "null",
        string text => $"\"{text}\"",
        char character => $"'{character}'",
        bool boolean => boolean ? "true" : "false",
        Enum enumValue => $"{enumValue.GetType().FullName}.{enumValue}",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "default"
    };

    private static string Constraints(IEnumerable<Type> arguments)
    {
        var values = new List<string>();
        foreach (var argument in arguments.Where(argument => argument.IsGenericParameter))
        {
            var constraints = new List<string>();
            var attributes = argument.GenericParameterAttributes;
            if (attributes.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint)) constraints.Add("class");
            if (attributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint)) constraints.Add("struct");
            constraints.AddRange(argument.GetGenericParameterConstraints().Select(candidate => TypeName(candidate)));
            if (attributes.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint)) constraints.Add("new()");
            if (constraints.Count > 0) values.Add($" where {argument.Name} : {string.Join(", ", constraints)}");
        }
        return string.Concat(values);
    }

    private static string GenericList(IEnumerable<Type> arguments)
    {
        var names = arguments.Select(argument => argument.Name).ToArray();
        return names.Length == 0 ? string.Empty : $"<{string.Join(",", names)}>";
    }

    // The flags cursor mirrors the compiler's pre-order [Nullable] encoding: every reference type and every
    // generic value type consumes one flag, a non-generic value type none, Nullable<T> only its argument's.
    private static string TypeName(Type type, NullabilityInfo? nullability = null, NullableFlags? flags = null)
    {
        if (type.IsByRef) return TypeName(type.GetElementType()!, nullability?.ElementType, flags) + "&";
        if (type.IsArray)
        {
            flags?.Next();
            var arrayName = TypeName(type.GetElementType()!, nullability?.ElementType, flags) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
            return NullableSuffix(type, nullability, arrayName);
        }
        if (type.IsGenericParameter)
        {
            // NullabilityInfoContext replaces an unannotated open type parameter with the parameter's declared
            // nullability, which makes an unconstrained T read as T?. The member's own flag keeps them apart.
            if (flags is null || type.IsValueType) return NullableSuffix(type, nullability, type.Name);
            return flags.Next() == NullableFlags.Annotated ? type.Name + "?" : type.Name;
        }
        var nullable = Nullable.GetUnderlyingType(type);
        if (nullable is not null) return TypeName(nullable, null, flags) + "?";
        if (!type.IsGenericType)
        {
            if (!type.IsValueType) flags?.Next();
            return NullableSuffix(type, nullability, (type.FullName ?? type.Name).Replace('+', '.'));
        }
        flags?.Next();
        var definition = type.GetGenericTypeDefinition();
        var name = (definition.FullName ?? definition.Name).Split('`')[0].Replace('+', '.');
        var arguments = type.GetGenericArguments();
        var nullabilityArguments = nullability?.GenericTypeArguments ?? [];
        var values = new string[arguments.Length];
        for (var index = 0; index < arguments.Length; index++)
        {
            values[index] = TypeName(arguments[index], index < nullabilityArguments.Length ? nullabilityArguments[index] : null, flags);
        }
        return NullableSuffix(type, nullability, $"{name}<{string.Join(",", values)}>");
    }

    // Reads the compiler-emitted NullableAttribute of a member, falling back to the nearest NullableContextAttribute.
    private sealed class NullableFlags(IReadOnlyList<byte> flags, byte context)
    {
        internal const byte Annotated = 2;
        private int index;

        internal static NullableFlags For(ParameterInfo parameter) => For(parameter.GetCustomAttributesData(), parameter.Member);
        internal static NullableFlags For(MemberInfo member, MemberInfo contextMember) => For(member.GetCustomAttributesData(), contextMember);

        private static NullableFlags For(IList<CustomAttributeData> attributes, MemberInfo contextMember)
        {
            var nullable = attributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            IReadOnlyList<byte> flags = nullable?.ConstructorArguments[0].Value switch
            {
                byte single => [single],
                IReadOnlyCollection<CustomAttributeTypedArgument> values => values.Select(value => (byte)value.Value!).ToArray(),
                _ => []
            };
            return new NullableFlags(flags, Context(contextMember));
        }

        private static byte Context(MemberInfo? member)
        {
            for (; member is not null; member = member.DeclaringType)
            {
                var context = member.GetCustomAttributesData().FirstOrDefault(attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute");
                if (context is not null) return (byte)context.ConstructorArguments[0].Value!;
            }
            return 0;
        }

        internal byte Next()
        {
            var value = flags.Count == 0 ? context : flags.Count == 1 ? flags[0] : index < flags.Count ? flags[index] : context;
            index++;
            return value;
        }
    }

    private static string NullableSuffix(Type type, NullabilityInfo? nullability, string value) =>
        !type.IsValueType && nullability?.ReadState == NullabilityState.Nullable ? value + "?" : value;

    private static bool IsApiMember(MethodBase? method) => method is not null && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);
    private static bool IsApiMember(FieldInfo field) => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly;
    private static bool IsApiProperty(PropertyInfo property) => IsApiMember(property.GetMethod) || IsApiMember(property.SetMethod);
    private static bool IsApiEvent(EventInfo @event) => IsApiMember(@event.AddMethod) || IsApiMember(@event.RemoveMethod);

    private static string Access(Type type) => type.IsPublic || type.IsNestedPublic ? "public" : type.IsNestedFamORAssem ? "protected-internal" : "protected";
    private static string Access(MethodBase method) => method.IsPublic ? "public" : method.IsFamilyOrAssembly ? "protected-internal" : "protected";
    private static string Access(FieldInfo field) => field.IsPublic ? "public" : field.IsFamilyOrAssembly ? "protected-internal" : "protected";
    private static string Access(PropertyInfo property) => Access((MethodBase?)property.GetMethod ?? property.SetMethod!);

    private static string TypeModifiers(Type type)
    {
        if (type.IsAbstract && type.IsSealed) return ", static";
        return (type.IsAbstract ? ", abstract" : string.Empty) + (type.IsSealed ? ", sealed" : string.Empty);
    }

    private static string MemberModifiers(MethodInfo method)
    {
        var values = new List<string>();
        if (method.IsStatic) values.Add("static");
        if (method.IsAbstract) values.Add("abstract");
        else if (method.IsVirtual && method.GetBaseDefinition() != method) values.Add(method.IsFinal ? "sealed-override" : "override");
        else if (method.IsVirtual && !method.IsFinal) values.Add("virtual");
        return values.Count == 0 ? string.Empty : " " + string.Join(' ', values);
    }

    private static bool IsInitOnly(MethodInfo setter) => setter.ReturnParameter.GetRequiredCustomModifiers().Any(type => type.FullName == "System.Runtime.CompilerServices.IsExternalInit");

    private static string MemberKey(MethodBase method) => $"{method.Name}({Parameters(method.GetParameters())})";

    // The extractor checks itself on fixtures of known shape before it is trusted with the library.
    internal static void RunSelfTest()
    {
        var signatures = Extract([typeof(ApiFixture<>), typeof(IApiFixture), typeof(ApiValue), typeof(ApiDelegate), typeof(ApiMode)]);
        var required = new[]
        {
            "field public static ApiMode.None : ApiMode const = 0",
            "field public static ApiFixture<T>.Version : System.Int32 const = 2",
            "method protected virtual ApiFixture<T>.Transform(System.String? value) : System.String?",
            "property public required ApiFixture<T>.Name : System.String? {get(public);init(public)}",
            "property public ApiFixture<T>.Matrix : System.Int32[,] {get(public);set(public)}",
            "property public ApiFixture<T>.Value : T {get(public);set(public)}",
            "property public ApiFixture<T>.Fallback : T? {get(public);set(public)}",
            "method public ApiFixture<T>.Wait(System.Threading.CancellationToken cancellationToken = default, System.Int32? limit = null) : System.Void"
        };
        foreach (var signature in required)
        {
            if (!signatures.Contains(signature, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"Public API extractor self-test failed for exact signature: {signature}");
            }
        }
    }
}

public interface IApiFixture { void Execute(); }
public readonly record struct ApiValue(int Value)
{
    public static ApiValue operator +(ApiValue left, ApiValue right) => new(left.Value + right.Value);
}
public delegate void ApiDelegate(string value);
public class ApiFixture<T> where T : class, new()
{
    public const int Version = 2;
    public ApiFixture(T value) => Value = value;
    public T Value { get; set; }
    public T? Fallback { get; set; }
    public required string? Name { get; init; }
    public int[,] Matrix { get; set; } = new int[0, 0];
    public event EventHandler? Changed;
    public TResult Convert<TResult>(Func<T, TResult> converter) where TResult : struct => converter(Value);
    protected virtual string? Transform(string? value) => value;
    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    public void Wait(CancellationToken cancellationToken = default, int? limit = null) => cancellationToken.ThrowIfCancellationRequested();
}
public enum ApiMode { None = 0, Active = 4 }

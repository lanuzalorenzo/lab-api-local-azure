using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Xml.Linq;
using EcommerceApi.Application.Abstractions;
using EcommerceApi.Application.Orders;
using EcommerceApi.Domain.Orders;
using EcommerceApi.Domain.Products;
using Xunit;

namespace EcommerceApi.Architecture.Tests;

/// <summary>
/// Enforces the dependency rule (ADR-0002). These tests fail the build if a layer
/// reaches into a layer it must not know about, which is the only way a diagram
/// stays true over time.
/// </summary>
public sealed class LayerDependencyTests
{
    private static readonly Dictionary<string, string[]> ReferenciasPermitidas = new()
    {
        ["EcommerceApi.Domain"] = [],
        ["EcommerceApi.Contracts"] = [],
        ["EcommerceApi.Application"] = ["EcommerceApi.Domain", "EcommerceApi.Contracts"],
        ["EcommerceApi.Infrastructure"] =
        [
            "EcommerceApi.Application",
            "EcommerceApi.Domain",
            "EcommerceApi.Contracts",
        ],
        ["EcommerceApi"] =
        [
            "EcommerceApi.Application",
            "EcommerceApi.Infrastructure",
            "EcommerceApi.Domain",
            "EcommerceApi.Contracts",
        ],
        ["OrderProcessor"] =
        [
            "EcommerceApi.Application",
            "EcommerceApi.Contracts",
            "EcommerceApi.Infrastructure",
            "EcommerceApi.Domain",
        ],
    };

    private static readonly Dictionary<short, OpCode> OpCodesPorValor =
        typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(campo => campo.FieldType == typeof(OpCode))
            .Select(campo => (OpCode)campo.GetValue(null)!)
            .ToDictionary(opcode => opcode.Value);

    private static List<string> ReferencedAssemblies(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToList();

    private static bool IsProjectAssembly(string name) =>
        name == "EcommerceApi" || name.StartsWith("EcommerceApi.", StringComparison.Ordinal);

    private static bool IsForbiddenInfrastructure(string name) =>
        name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
        name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
        name.StartsWith("Npgsql", StringComparison.Ordinal) ||
        name.StartsWith("System.Net.Http", StringComparison.Ordinal) ||
        name.StartsWith("Microsoft.Data.SqlClient", StringComparison.Ordinal) ||
        name.StartsWith("System.Data.SqlClient", StringComparison.Ordinal);

    [Fact]
    public void Domain_DoesNotReferenceAnyOtherProject()
    {
        var forbidden = ReferencedAssemblies(typeof(Order).Assembly)
            .Where(IsProjectAssembly)
            .Where(name => name != "EcommerceApi.Domain")
            .ToList();

        Assert.Empty(forbidden);
    }

    [Fact]
    public void Domain_DoesNotReferenceInfrastructureFrameworks()
    {
        var forbidden = ReferencedAssemblies(typeof(Order).Assembly)
            .Where(IsForbiddenInfrastructure)
            .ToList();

        Assert.Empty(forbidden);
    }

    [Fact]
    public void Application_OnlyReferencesDomainAndContracts()
    {
        var forbidden = ReferencedAssemblies(typeof(ICreateOrderHandler).Assembly)
            .Where(IsProjectAssembly)
            .Where(name => name is not ("EcommerceApi.Domain" or "EcommerceApi.Contracts"))
            .ToList();

        Assert.Empty(forbidden);
    }

    [Fact]
    public void Application_DoesNotReferenceInfrastructureFrameworks()
    {
        var forbidden = ReferencedAssemblies(typeof(ICreateOrderHandler).Assembly)
            .Where(IsForbiddenInfrastructure)
            .ToList();

        Assert.Empty(forbidden);
    }

    [Fact]
    public void Infrastructure_DoesNotReferenceTheHost()
    {
        var forbidden = ReferencedAssemblies(typeof(Infrastructure.Persistence.SqliteOrderRepository).Assembly)
            .Where(name => name is "EcommerceApi" or "OrderProcessor")
            .ToList();

        Assert.Empty(forbidden);
    }

    [Fact]
    public void Controllers_DoNotDependOnInfrastructure()
    {
        var controllerAssembly = typeof(Controllers.OrdersController).Assembly;

        var offenders = controllerAssembly.GetTypes()
            .Where(type => type.Namespace == "EcommerceApi.Controllers" && type.IsClass && !type.IsAbstract)
            .SelectMany(type => TypesUsedBy(type).Select(used => (Controller: type, Used: used)))
            .Where(pair => IsNamespace(pair.Used, "EcommerceApi.Infrastructure"))
            .Select(pair => $"{pair.Controller.Name} -> {pair.Used.FullName}")
            .Distinct()
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Projects_DeclareOnlyAllowedProjectReferences()
    {
        var root = RepositoryRoot();
        var projects = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !Path.GetRelativePath(root, path).StartsWith($"tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !Path.GetRelativePath(root, path).StartsWith($"eng{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !Path.GetFileName(path).EndsWith("Tests.csproj", StringComparison.Ordinal))
            .ToList();

        var offenders = new List<string>();
        foreach (var path in projects)
        {
            var project = Path.GetFileNameWithoutExtension(path);
            if (!ReferenciasPermitidas.TryGetValue(project, out var allowed))
            {
                offenders.Add($"{project}: project without a reference rule");
                continue;
            }

            var declared = XDocument.Load(path)
                .Descendants()
                .Where(element => element.Name.LocalName == "ProjectReference")
                .Select(element => element.Attribute("Include")?.Value)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => Path.GetFileNameWithoutExtension(value!.Replace('\\', Path.DirectorySeparatorChar)))
                .ToList();

            offenders.AddRange(declared
                .Where(reference => !allowed.Contains(reference, StringComparer.Ordinal))
                .Select(reference => $"{project} -> {reference}"));
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Aggregates_DoNotExposePublicSetters()
    {
        var aggregateTypes = new[] { typeof(Order), typeof(Product) };

        var offenders = aggregateTypes
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(property => property.SetMethod?.IsPublic == true)
            .Select(property => $"{property.DeclaringType?.Name}.{property.Name}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Domain_DoesNotUseDataAnnotations()
    {
        var forbidden = ReferencedAssemblies(typeof(Order).Assembly)
            .Where(name => name is "System.ComponentModel.Annotations"
                or "System.ComponentModel.DataAnnotations")
            .ToList();

        Assert.Empty(forbidden);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "EcommerceApi.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private static bool IsNamespace(Type type, string prefix) =>
        type.Namespace == prefix ||
        type.Namespace?.StartsWith($"{prefix}.", StringComparison.Ordinal) == true;

    private static List<Type> TypesUsedBy(Type type)
    {
        var used = new List<Type>();
        if (type.BaseType is not null)
        {
            used.AddRange(Flatten(type.BaseType));
        }

        foreach (var @interface in type.GetInterfaces())
        {
            used.AddRange(Flatten(@interface));
        }

        const BindingFlags Declared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var field in type.GetFields(Declared))
        {
            used.AddRange(Flatten(field.FieldType));
        }

        foreach (var property in type.GetProperties(Declared))
        {
            used.AddRange(Flatten(property.PropertyType));
        }

        foreach (var @event in type.GetEvents(Declared))
        {
            if (@event.EventHandlerType is not null)
            {
                used.AddRange(Flatten(@event.EventHandlerType));
            }
        }

        var methods = type.GetMethods(Declared).Cast<MethodBase>()
            .Concat(type.GetConstructors(Declared));
        foreach (var method in methods)
        {
            if (method is MethodInfo info && info.ReturnType != typeof(void))
            {
                used.AddRange(Flatten(info.ReturnType));
            }

            foreach (var parameter in method.GetParameters())
            {
                used.AddRange(Flatten(parameter.ParameterType));
            }

            used.AddRange(TypesInBody(method));
        }

        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            used.AddRange(TypesUsedBy(nested));
        }

        return used;
    }

    private static IEnumerable<Type> Flatten(Type type)
    {
        yield return type;

        if (type.HasElementType && type.GetElementType() is { } element)
        {
            foreach (var nested in Flatten(element))
            {
                yield return nested;
            }
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                foreach (var nested in Flatten(argument))
                {
                    yield return nested;
                }
            }
        }
    }

    private static List<Type> TypesInBody(MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null)
        {
            return [];
        }

        var used = new List<Type>();
        foreach (var variable in body.LocalVariables)
        {
            used.AddRange(Flatten(variable.LocalType));
        }

        foreach (var clause in body.ExceptionHandlingClauses)
        {
            if (clause.CatchType is not null)
            {
                used.AddRange(Flatten(clause.CatchType));
            }
        }

        var il = body.GetILAsByteArray();
        if (il is null)
        {
            return used;
        }

        var position = 0;
        while (position < il.Length)
        {
            var firstByte = il[position++];
            OpCode opcode;
            if (firstByte == 0xFE)
            {
                var secondByte = il[position++];
                opcode = OpCodesPorValor[(short)((0xFE << 8) | secondByte)];
            }
            else
            {
                opcode = OpCodesPorValor[firstByte];
            }

            switch (opcode.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    position += 1;
                    break;
                case OperandType.InlineVar:
                    position += 2;
                    break;
                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.InlineString:
                case OperandType.InlineSig:
                case OperandType.ShortInlineR:
                    position += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    position += 8;
                    break;
                case OperandType.InlineSwitch:
                    var targets = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(position));
                    position += 4 + (targets * 4);
                    break;
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    var token = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(position));
                    position += 4;
                    var member = ResolveMember(method, token);
                    if (member is not null)
                    {
                        used.AddRange(TypesOf(member));
                    }

                    break;
                default:
                    throw new InvalidOperationException($"Unsupported IL operand type: {opcode.OperandType}.");
            }
        }

        return used;
    }

    private static MemberInfo? ResolveMember(MethodBase method, int token)
    {
        try
        {
            var typeArguments = method.DeclaringType?.IsGenericType == true
                ? method.DeclaringType.GetGenericArguments()
                : Type.EmptyTypes;
            var methodArguments = method.IsGenericMethod
                ? method.GetGenericArguments()
                : Type.EmptyTypes;
            return method.Module.ResolveMember(token, typeArguments, methodArguments);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private static IEnumerable<Type> TypesOf(MemberInfo member)
    {
        switch (member)
        {
            case Type type:
                return Flatten(type);
            case MethodBase method:
                var methodTypes = new List<Type>();
                if (method.DeclaringType is not null)
                {
                    methodTypes.AddRange(Flatten(method.DeclaringType));
                }

                if (method is MethodInfo info && info.ReturnType != typeof(void))
                {
                    methodTypes.AddRange(Flatten(info.ReturnType));
                }

                foreach (var parameter in method.GetParameters())
                {
                    methodTypes.AddRange(Flatten(parameter.ParameterType));
                }

                if (method.IsGenericMethod)
                {
                    foreach (var argument in method.GetGenericArguments())
                    {
                        methodTypes.AddRange(Flatten(argument));
                    }
                }

                return methodTypes;
            case FieldInfo field:
                var fieldTypes = new List<Type>();
                if (field.DeclaringType is not null)
                {
                    fieldTypes.AddRange(Flatten(field.DeclaringType));
                }

                fieldTypes.AddRange(Flatten(field.FieldType));
                return fieldTypes;
            default:
                return [];
        }
    }
}

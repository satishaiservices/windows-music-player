using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Raga.Tests;

public sealed class OfflineSecurityAuditTests
{
    private static readonly string[] ForbiddenAssemblyNames =
    [
        "System.Net.Http",
        "System.Net.Sockets",
        "System.Net.WebClient",
        "System.Net.Requests",
        "System.Net.WebSockets",
        "System.Net.WebSockets.Client",
        "System.Net.Ping",
        "System.Net.Mail"
    ];

    private static readonly string[] ForbiddenTypePrefixes =
    [
        "System.Net.Http.",
        "System.Net.Sockets.",
        "System.Net.WebClient",
        "System.Net.HttpWebRequest",
        "System.Net.HttpWebResponse",
        "System.Net.WebRequest",
        "System.Net.WebSockets."
    ];

    [Fact]
    public void RagaAssembly_ContainsZeroNetworkOrHttpClientReferences()
    {
        Assembly ragaAssembly = typeof(Raga.App).Assembly;

        // 1. Check referenced assemblies.
        foreach (AssemblyName referenced in ragaAssembly.GetReferencedAssemblies())
        {
            string? name = referenced.Name;
            Assert.DoesNotContain(
                ForbiddenAssemblyNames,
                forbidden => string.Equals(name, forbidden, StringComparison.OrdinalIgnoreCase));
        }

        // 2. Scan PE metadata TypeRefs and AssemblyRefs directly to catch all IL-level references.
        string assemblyPath = ragaAssembly.Location;
        Assert.False(string.IsNullOrWhiteSpace(assemblyPath));
        Assert.True(File.Exists(assemblyPath));

        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        MetadataReader reader = peReader.GetMetadataReader();

        foreach (AssemblyReferenceHandle asmHandle in reader.AssemblyReferences)
        {
            AssemblyReference asmRef = reader.GetAssemblyReference(asmHandle);
            string asmName = reader.GetString(asmRef.Name);
            Assert.DoesNotContain(
                ForbiddenAssemblyNames,
                forbidden => string.Equals(asmName, forbidden, StringComparison.OrdinalIgnoreCase));
        }

        foreach (TypeReferenceHandle typeHandle in reader.TypeReferences)
        {
            TypeReference typeRef = reader.GetTypeReference(typeHandle);
            string ns = reader.GetString(typeRef.Namespace);
            string name = reader.GetString(typeRef.Name);
            string fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";

            foreach (string forbiddenPrefix in ForbiddenTypePrefixes)
            {
                Assert.False(
                    fullName.StartsWith(forbiddenPrefix, StringComparison.Ordinal),
                    $"Forbidden network API reference detected in Raga assembly: {fullName}");
            }
        }

        // 3. Verify all reflected fields/properties/methods have zero outbound network types.
        foreach (Type type in ragaAssembly.GetTypes())
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                AssertNotNetworkType(field.FieldType);
            }

            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                AssertNotNetworkType(method.ReturnType);
                foreach (ParameterInfo param in method.GetParameters())
                {
                    AssertNotNetworkType(param.ParameterType);
                }
            }
        }
    }

    private static void AssertNotNetworkType(Type type)
    {
        string fullName = type.FullName ?? type.Name;
        foreach (string forbiddenPrefix in ForbiddenTypePrefixes)
        {
            Assert.False(
                fullName.StartsWith(forbiddenPrefix, StringComparison.Ordinal),
                $"Forbidden network type detected via reflection: {fullName}");
        }
    }
}

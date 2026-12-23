using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>
/// Trên .NET 10, <c>mảng.Contains(...)</c> trong biểu thức truy vấn được biên dịch thành MemoryExtensions.Contains
/// (ReadOnlySpan) và EF Core 8 ném lỗi khi chạy, dù build vẫn qua. Dùng List thay cho mảng.
/// </summary>
public class ArrayContainsInQueryTests
{
    private const byte LdToken = 0xD0;

    [Theory]
    [InlineData("StoryPlatform.Application")]
    [InlineData("StoryPlatform.Infrastructure")]
    [InlineData("StoryPlatform.Api")]
    public void Queries_DoNotCallContainsOnArrays(string assembly) =>
        Assert.Empty(MethodsWithSpanCallsInExpressions(Assembly.Load(assembly)));

    [Fact]
    public void Scan_FindsArrayContainsInAnExpression()
    {
        var found = MethodsWithSpanCallsInExpressions(typeof(ArrayContainsInQueryTests).Assembly);

        Assert.Contains(found, x => x.EndsWith("." + nameof(ArrayFilter), StringComparison.Ordinal));
        Assert.DoesNotContain(found, x => x.EndsWith("." + nameof(ListFilter), StringComparison.Ordinal));
    }

    private static Expression<Func<int, bool>> ArrayFilter(int[] ids) => x => ids.Contains(x);
    private static Expression<Func<int, bool>> ListFilter(List<int> ids) => x => ids.Contains(x);

    // Cây biểu thức nạp phương thức bằng ldtoken; lời gọi thường (call) tới MemoryExtensions không bị tính.
    private static List<string> MethodsWithSpanCallsInExpressions(Assembly assembly)
    {
        using var pe = new PEReader(File.OpenRead(assembly.Location));
        var reader = pe.GetMetadataReader();
        var spanCalls = Enumerable.Range(1, reader.GetTableRowCount(TableIndex.MethodSpec))
            .Select(MetadataTokens.MethodSpecificationHandle)
            .Where(x => IsMemoryExtension(reader, reader.GetMethodSpecification(x).Method))
            .Select(x => MetadataTokens.GetToken(x))
            .ToHashSet();

        var found = new List<string>();
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0) continue;
            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            for (var i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != LdToken || !spanCalls.Contains(BitConverter.ToInt32(il, i + 1))) continue;
                found.Add($"{TypeName(reader, method.GetDeclaringType())}.{reader.GetString(method.Name)}");
                break;
            }
        }
        return found;
    }

    private static bool IsMemoryExtension(MetadataReader reader, EntityHandle method)
    {
        if (method.Kind != HandleKind.MemberReference) return false;
        var parent = reader.GetMemberReference((MemberReferenceHandle)method).Parent;
        return parent.Kind == HandleKind.TypeReference &&
            reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name) == nameof(MemoryExtensions);
    }

    private static string TypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var name = reader.GetString(type.Name);
        return type.GetDeclaringType().IsNil ? name : $"{TypeName(reader, type.GetDeclaringType())}/{name}";
    }
}

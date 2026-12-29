using Microsoft.Extensions.Configuration;
using Npgsql;
using StoryPlatform.Infrastructure;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.Persistence;

public class ConnectionStringHelperTests
{
    private const string Base = "Host=db.test;Database=story;Username=app;Password=test";

    [Fact]
    public void GetConnectionString_NoPoolSize_LimitsPoolSoTwoOverlappingTasksFit()
    {
        var result = Read(Base);

        Assert.Equal(30, result.MaxPoolSize);
        Assert.Equal("db.test", result.Host);
        Assert.Equal("story", result.Database);
        Assert.Equal("app", result.Username);
        Assert.Equal("test", result.Password);
    }

    [Theory]
    [InlineData("Maximum Pool Size=12")]
    [InlineData("MaxPoolSize=12")]
    [InlineData("maximum pool size=12")]
    public void GetConnectionString_ConfiguredPoolSize_IsKept(string setting) =>
        Assert.Equal(12, Read($"{Base};{setting}").MaxPoolSize);

    private static NpgsqlConnectionStringBuilder Read(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = connectionString })
            .Build();
        return new NpgsqlConnectionStringBuilder(ConnectionStringHelper.GetConnectionString(configuration));
    }
}

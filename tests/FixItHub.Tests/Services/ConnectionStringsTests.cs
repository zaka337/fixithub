using FixItHub.Infrastructure;
using Xunit;

namespace FixItHub.Tests.Services;

public class ConnectionStringsTests
{
    [Fact]
    public void Postgres_url_becomes_npgsql_key_value_string()
    {
        var result = ConnectionStrings.NormalisePostgres("postgres://app:p%40ss@db.example.com:5432/fixithub");
        Assert.Contains("Host=db.example.com", result);
        Assert.Contains("Database=fixithub", result);
        Assert.Contains("Username=app", result);
        Assert.Contains("Password=p@ss", result);
    }

    [Fact]
    public void Key_value_postgres_string_passes_through()
    {
        const string value = "Host=postgres;Port=5432;Database=fixithub;Username=fixithub";
        Assert.Equal(value, ConnectionStrings.NormalisePostgres(value));
    }

    [Theory]
    [InlineData("redis://red-abc:6379", "red-abc:6379")]
    [InlineData("rediss://default:secret@host:6380", "host:6380,password=secret,ssl=true")]
    [InlineData("redis:6379", "redis:6379")]
    public void Redis_url_becomes_stackexchange_string(string input, string expected)
        => Assert.Equal(expected, ConnectionStrings.NormaliseRedis(input));
}

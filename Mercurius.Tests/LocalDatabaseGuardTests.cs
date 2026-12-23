using System;
using Mercurius.Services;
using Xunit;

namespace Mercurius.Tests
{
    /// <summary>Running on localhost must only ever reach a SQL Server on the same computer.</summary>
    public class LocalDatabaseGuardTests
    {
        [Theory]
        [InlineData("localhost")]
        [InlineData(".")]
        [InlineData(@".\SQLEXPRESS")]
        [InlineData("(local)")]
        [InlineData(@"(localdb)\MSSQLLocalDB")]
        [InlineData("127.0.0.1,1433")]
        [InlineData("tcp:localhost,1433")]
        [InlineData("[::1]")]
        [InlineData(@"\\.\pipe\sql\query")]
        public void ThisComputer_IsAllowed(string server) => LocalDatabaseGuard.Check($"Server={server};Database=MercuriusLocalDev;Trusted_Connection=True");

        [Theory]
        [InlineData("sql1.example.com")]
        [InlineData("tcp:sql1.example.com,1433")]
        [InlineData(@"SHOP-SERVER\SQLEXPRESS")]
        [InlineData("192.168.1.20")]
        [InlineData("localhost.example.com")]
        [InlineData(@"\\OTHERPC\pipe\sql\query")]
        public void AnotherServer_IsRefused_ByName(string server)
        {
            var error = Assert.Throws<InvalidOperationException>(() => LocalDatabaseGuard.Check($"Server={server};Database=Live;User Id=x;Password=secret-word"));
            Assert.Contains("Refusing to start", error.Message);
            Assert.DoesNotContain("secret-word", error.Message);
        }

        [Fact]
        public void ThisComputersOwnName_IsAllowed() => Assert.True(LocalDatabaseGuard.IsLocal($"Server={Environment.MachineName}"));
    }
}

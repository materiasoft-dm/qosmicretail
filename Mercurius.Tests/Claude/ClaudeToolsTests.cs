using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mercurius.Services.Claude;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Mercurius.Tests.Claude
{
    /// <summary>
    /// Claude's tools name API endpoints and their fields as text, so a renamed route or field would only show up when
    /// Claude tried it. These check every tool against the controllers.
    /// </summary>
    public class ClaudeToolsTests
    {
        // Filled in by the server, or left over from the record an edit starts from.
        private static readonly string[] SetByServer = { "utcOffsetMinutes" };

        public static TheoryData<string> Names => new(ClaudeTools.All.Select(t => t.Name));

        private static MethodInfo? FindAction(ClaudeTool tool) =>
            typeof(ApiKeys).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t))
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly), (type, method) => (type, method))
                .Where(x => x.method.GetCustomAttributes<HttpMethodAttribute>().Any(a => a.HttpMethods.Contains(tool.Method)
                    && Clean(string.Join("/", new[] { x.type.GetCustomAttribute<RouteAttribute>()?.Template, a.Template }.Where(p => !string.IsNullOrEmpty(p)))) == tool.Path))
                .Select(x => x.method).FirstOrDefault();

        private static string Clean(string route) => Regex.Replace(route, @"\{(\w+)[^}]*\}", "{$1}");

        [Theory, MemberData(nameof(Names))]
        public void Tool_MatchesItsEndpoint(string name)
        {
            var tool = ClaudeTools.All.Single(t => t.Name == name);
            var action = FindAction(tool);
            Assert.True(action != null, $"No API endpoint for {tool.Method} {tool.Path}");

            var parameters = action!.GetParameters();
            var body = parameters.FirstOrDefault(p => p.ParameterType.Namespace?.StartsWith("Mercurius.Shared") == true);
            var known = parameters.Select(p => p.Name!).ToHashSet();
            if (body != null) known.UnionWith(body.ParameterType.GetProperties().Select(p => JsonNamingPolicyCamel(p.Name)));

            var args = tool.Batch ? tool.Args.Single().Fields! : tool.Args;
            foreach (var arg in args.Where(a => !SetByServer.Contains(a.Name))) Assert.Contains(arg.Name, known);
            if (tool.UsesTimeZone) Assert.Contains("utcOffsetMinutes", known);

            foreach (var list in args.Where(a => a.Fields != null))
            {
                var row = body!.ParameterType.GetProperties().Single(p => JsonNamingPolicyCamel(p.Name) == list.Name).PropertyType.GetGenericArguments()[0];
                foreach (var field in list.Fields!) Assert.Contains(field.Name, row.GetProperties().Select(p => JsonNamingPolicyCamel(p.Name)));
            }
        }

        [Fact]
        public void Names_AreUnique_AndViewToolsOnlyRead()
        {
            Assert.Equal(ClaudeTools.All.Count, ClaudeTools.All.Select(t => t.Name).Distinct().Count());
            Assert.All(ClaudeTools.All, t => Assert.Equal(t.Kind == ToolKind.View, t.Method == "GET"));
            Assert.All(ClaudeTools.All, t => Assert.DoesNotMatch("users|roles|api-keys|token|auth|password|platform", t.Path));
        }

        [Fact]
        public void Check_RefusesMisspelledWrongAndMissingArguments()
        {
            var tool = ClaudeTools.All.Single(t => t.Name == "adjust_stock");
            Assert.Null(ClaudeConnection.Check(tool.AllArgs, new JsonObject { ["productId"] = 1, ["reasonId"] = 2, ["quantity"] = 1.5 }));
            Assert.Contains("Unknown argument \"qty\"", ClaudeConnection.Check(tool.AllArgs, new JsonObject { ["productId"] = 1, ["reasonId"] = 2, ["qty"] = 1 }));
            Assert.Contains("type integer", ClaudeConnection.Check(tool.AllArgs, new JsonObject { ["productId"] = "1", ["reasonId"] = 2, ["quantity"] = 1 }));
            Assert.Contains("\"quantity\" is required", ClaudeConnection.Check(tool.AllArgs, new JsonObject { ["productId"] = 1, ["reasonId"] = 2 }));
            var batch = ClaudeTools.All.Single(t => t.Name == "update_products");
            Assert.Contains("Unknown argument \"price\"", ClaudeConnection.Check(batch.AllArgs, new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = 1, ["price"] = 5 }) }));
        }

        [Fact]
        public void LongList_IsSearchedSortedAndCut()
        {
            var rows = new JsonArray(Enumerable.Range(1, 5).Select(i => (JsonNode)new JsonObject { ["name"] = i % 2 == 0 ? "Even" : "Odd", ["netSales"] = i }).ToArray());
            var (page, matching) = ClaudeConnection.CutList(rows, new JsonObject { ["search"] = "odd", ["sortBy"] = "netSales", ["limit"] = 2 });
            Assert.Equal(3, matching);
            Assert.Equal(new[] { 5, 3 }, page.Select(r => r!["netSales"]!.GetValue<int>()));
        }

        private static string JsonNamingPolicyCamel(string name) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(name);
    }
}

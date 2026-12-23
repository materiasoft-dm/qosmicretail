using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mercurius.Services.Claude
{
    public enum ToolKind { View, Change, Risky }

    /// <summary>One argument of a tool. Named exactly like the API's own field, so it can be passed straight on.</summary>
    public sealed record ToolArg(string Name, string Type, string Description, bool Required = false)
    {
        public string[]? Choices { get; init; }
        // For lists: what each entry holds.
        public ToolArg[]? Fields { get; init; }

        public JsonObject Schema()
        {
            var schema = new JsonObject { ["type"] = Type, ["description"] = Description };
            if (Choices != null) schema["enum"] = new JsonArray(Choices.Select(c => (JsonNode)c).ToArray());
            if (Fields != null) schema["items"] = ObjectSchema(Fields);
            return schema;
        }

        public static JsonObject ObjectSchema(IEnumerable<ToolArg> fields)
        {
            var list = fields.ToList();
            return new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject(list.Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Schema()))),
                ["required"] = new JsonArray(list.Where(f => f.Required).Select(f => (JsonNode)f.Name).ToArray()),
                ["additionalProperties"] = false
            };
        }
    }

    /// <summary>
    /// Something Claude can do: one request to this app's API (<see cref="ToolApiCaller"/>). Who may use it isn't
    /// repeated here; it's read from the API endpoint's own [Authorize] attributes.
    /// </summary>
    public sealed record ClaudeTool(string Name, string Title, ToolKind Kind, string Method, string Path, string Description, params ToolArg[] Args)
    {
        /// <summary>Sends the user's time zone, so "today" and dates are the shop's.</summary>
        public bool UsesTimeZone { get; init; }
        /// <summary>An edit that keeps every field Claude didn't mention: the record is read from here first (a list is searched by id).</summary>
        public string? EditsFrom { get; init; }
        /// <summary>Fills in or reshapes the request body before it's sent.</summary>
        public Action<JsonObject>? Prepare { get; init; }
        /// <summary>A long list in the answer: searched, sorted and cut here, since the API returns all of it.</summary>
        public string? LongList { get; init; }
        /// <summary>Fields taken out of the answer before Claude sees it.</summary>
        public string[] Withhold { get; init; } = [];
        /// <summary>Runs once per entry of the "items" argument, with that entry as the arguments.</summary>
        public bool Batch { get; init; }

        public IEnumerable<ToolArg> AllArgs => LongList == null ? Args : Args.Concat(ListArgs);

        private static readonly ToolArg[] ListArgs =
        [
            new("search", "string", "Only rows containing this text."),
            new("sortBy", "string", "Field of the rows to sort by, highest first unless ascending is true."),
            new("ascending", "boolean", "Sort lowest first."),
            new("skip", "integer", "Rows to skip, to read on. Default 0."),
            new("limit", "integer", "Most rows to return. Default 50, at most 200."),
        ];

        public JsonElement InputSchema() => JsonSerializer.SerializeToElement(ToolArg.ObjectSchema(AllArgs));
    }
}

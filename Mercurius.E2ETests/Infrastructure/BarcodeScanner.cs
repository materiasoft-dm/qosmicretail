using Microsoft.Playwright;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>
/// A USB barcode scanner as the browser sees one: a keyboard that types a code in a few milliseconds per character and then presses
/// Enter. The keys carry their own times, so a busy computer can't make a scan look like someone typing.
/// </summary>
public sealed class BarcodeScanner
{
    private readonly ICDPSession _keyboard;

    private BarcodeScanner(ICDPSession keyboard) => _keyboard = keyboard;

    public static async Task<BarcodeScanner> PlugInAsync(IPage page) => new(await page.Context.NewCDPSessionAsync(page));

    /// <param name="ending">The key it presses after the code: Enter, Tab, or null for a scanner that is set to press none.</param>
    public async Task ScanAsync(string code, string? ending = "Enter")
    {
        var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var sent = new List<Task>();
        void Press(string key, string keyCode, int windowsKeyCode, string? text)
        {
            foreach (var type in new[] { "keyDown", "keyUp" })
            {
                var press = new Dictionary<string, object> { ["type"] = type, ["timestamp"] = at, ["key"] = key, ["code"] = keyCode, ["windowsVirtualKeyCode"] = windowsKeyCode };
                if (type == "keyDown" && text != null) press["text"] = text;
                sent.Add(_keyboard.SendAsync("Input.dispatchKeyEvent", press));
                at += 0.002;
            }
        }

        // Not one by one: waiting for each answer would make it as slow as the page is.
        foreach (var c in code)
        {
            Press(c.ToString(), char.IsAsciiDigit(c) ? $"Digit{c}" : char.IsAsciiLetter(c) ? $"Key{char.ToUpperInvariant(c)}" : "", c == '-' ? 189 : char.ToUpperInvariant(c), c.ToString());
        }
        if (ending == "Enter") Press("Enter", "Enter", 13, "\r");
        if (ending == "Tab") Press("Tab", "Tab", 9, null);
        await Task.WhenAll(sent);
    }
}

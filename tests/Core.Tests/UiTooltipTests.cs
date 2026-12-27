using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DragonbornsLedger.Tests;

public sealed class UiTooltipTests
{
    [Fact]
    public void AllInteractiveControls_HaveTooltipsAndNoForbiddenPhrases()
    {
        var repoRoot = FindRepoRoot();
        var indexPath = Path.Combine(repoRoot, "src", "App", "web", "index.html");
        var appJsPath = Path.Combine(repoRoot, "src", "App", "web", "app.js");
        var mainXamlPath = Path.Combine(repoRoot, "src", "App", "MainWindow.xaml");

        var html = File.ReadAllText(indexPath);
        var js = File.ReadAllText(appJsPath);
        var xaml = File.ReadAllText(mainXamlPath);

        // 1) Every <button>, <input>, <select> in index.html must carry a non-empty data-tip attribute.
        var missingHtml = new List<string>();
        foreach (Match m in Regex.Matches(html, @"<(button|input|select)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var tag = m.Value;
            var tipMatch = Regex.Match(tag, @"data-tip\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase);
            if (!tipMatch.Success || string.IsNullOrWhiteSpace(tipMatch.Groups[1].Value))
            {
                missingHtml.Add(tag);
            }
        }
        Assert.Empty(missingHtml);

        // 2) Every Button, ComboBox, CheckBox in MainWindow.xaml must carry a ToolTip attribute.
        var xDoc = XDocument.Parse(xaml);
        var missingXaml = new List<string>();
        foreach (var el in xDoc.Descendants())
        {
            if (el.Name.LocalName is "Button" or "ComboBox" or "CheckBox")
            {
                var tip = el.Attribute("ToolTip")?.Value;
                if (string.IsNullOrWhiteSpace(tip))
                {
                    missingXaml.Add(el.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value ?? el.Name.LocalName);
                }
            }
        }
        Assert.Empty(missingXaml);

        // 3) Plain-word checks: never write "your level" or the competitor menu name in UI files.
        var forbiddenUi = new[] { "your level", string.Concat("Sky", "UI") };
        foreach (var (name, content) in new[] { ("index.html", html), ("app.js", js), ("MainWindow.xaml", xaml) })
        {
            foreach (var phrase in forbiddenUi)
            {
                Assert.DoesNotContain(phrase, content, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DragonbornsLedger.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repo root.");
    }
}

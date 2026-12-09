using System;
using System.Collections.Generic;
using System.IO;

namespace ThoseDamnMods.Tests;

/// <summary>Checks that the methods feeding tab labels draw nothing.</summary>
//
// This suite exists because of a bug that shipped. A tab's label is built while the tab bar is
// being laid out, by a small method that counts something - "Safe to delete (12)". An explainer
// paragraph was added to one of those counting methods instead of to the tab body next to it, and
// the result was a window with three tabs' worth of prose drawn on top of itself in a band across
// the top: ImGui simply drew the text wherever the cursor happened to be, which during tab-bar
// construction is not where any window content belongs.
//
// Nothing about it looked wrong in the source. The call sat among other perfectly ordinary lines,
// the project compiled, every other test passed, and the only way to see it was to load the
// plugin in the game and look. That is exactly the kind of mistake worth spending a test on, so
// the rule is now mechanical: a method whose job is to return a label or a count does not draw.
public static class LabelTest
{
    private const string SolutionFile = "ThoseDamnMods.sln";

    /// <summary>Anything that puts pixels on screen. Substrings, matched against the body.</summary>
    private static readonly string[] Drawing =
    [
        "ImGui.", "ImRaii.", "UiHelpers.",
    ];

    public static void Run()
    {
        Harness.Case("the methods that build tab labels draw nothing");

        var root = FindRoot();

        if (root is null)
        {
            Harness.Check("the repository root was found", false);
            return;
        }

        var windows = Path.Combine(root, "ThoseDamnMods", "Windows");
        var checkedMethods = 0;
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(windows, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);

            foreach (var (method, body) in Bodies(text))
            {
                // The naming convention is the contract: a method called SomethingLabel or
                // SomethingCount is called from the tab bar, so it is held to this rule.
                if (!method.EndsWith("Label", StringComparison.Ordinal)
                    && !method.EndsWith("Count", StringComparison.Ordinal))
                    continue;

                checkedMethods++;

                foreach (var call in Drawing)
                {
                    if (!body.Contains(call, StringComparison.Ordinal)) continue;

                    offenders.Add($"{name}: {method}() calls {call}");
                }
            }
        }

        Harness.Check($"no label or count method draws ({checkedMethods} checked)",
            offenders.Count == 0);

        foreach (var offender in offenders) Console.WriteLine("      " + offender);

        // Without this the suite could pass by finding nothing at all - a renamed folder, a moved
        // file, or a convention that drifted would all read as success.
        Harness.Check("the label methods were actually found", checkedMethods >= 8);

        // And the matcher has to bite, or the check above is just counting.
        var sample = "private string SafeLabel()\n{\n    UiHelpers.Explainer(\"x\");\n    return \"\";\n}";
        var found = false;

        foreach (var (method, body) in Bodies(sample))
            if (method == "SafeLabel" && body.Contains("UiHelpers.", StringComparison.Ordinal))
                found = true;

        Harness.Check("the matcher catches a known-bad method", found);
    }

    /// <summary>Every method in the file, paired with its body, by counting braces.</summary>
    //
    // Deliberately crude rather than a real parser: it only has to find `Name(` followed by a
    // brace-balanced block, which is what every method in this project looks like. A construct it
    // cannot read yields nothing for that method, which the "actually found" check above would
    // notice if it ever started happening across the board.
    private static IEnumerable<(string Method, string Body)> Bodies(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '(') continue;

            var end = i;
            var start = i;

            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
                start--;

            if (start == end) continue;

            var name = text[start..end];

            // Walk to the body, allowing the parameter list and anything between it and the brace
            // (a return type's generics are behind us; an expression body is not a method body we
            // need to read, and `;` or `=>` bails out).
            var depth = 0;
            var j = i;

            for (; j < text.Length; j++)
            {
                if (text[j] == '(') depth++;
                else if (text[j] == ')') depth--;

                if (depth == 0) break;
            }

            if (j >= text.Length) continue;

            var k = j + 1;

            while (k < text.Length && char.IsWhiteSpace(text[k])) k++;

            if (k >= text.Length || text[k] != '{') continue;

            depth = 0;
            var body = k;

            for (; body < text.Length; body++)
            {
                if (text[body] == '{') depth++;
                else if (text[body] == '}') depth--;

                if (depth == 0) break;
            }

            if (body >= text.Length) continue;

            yield return (name, text[k..body]);

            i = k;
        }
    }

    private static string? FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
                return directory.FullName;

            directory = directory.Parent;
        }

        return null;
    }
}

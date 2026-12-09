using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Llm;

/// <summary>Which shape of HTTP API the local model speaks.</summary>
//
// Two covers everything people actually run locally. Ollama has its own /api/chat; LM Studio,
// llama.cpp's server, vLLM, Jan, LocalAI and text-generation-webui all expose the OpenAI chat
// shape at /v1/chat/completions. Nothing here needs streaming or tools, so that is the whole
// difference between them: one field name and one path.
public enum LlmApiStyle
{
    Ollama,
    OpenAiCompatible,
}

/// <summary>What came back from asking a local model about one mod.</summary>
public readonly record struct LlmAnswer(bool Ok, List<string> Tags, string Why);

/// <summary>Asks a model running on this machine to tag one mod.</summary>
//
// Entirely optional and off unless an endpoint is configured. Two things about it are deliberate
// rather than incidental:
//
// The endpoint must be a loopback address unless the user explicitly says otherwise, and the
// refusal says why. What gets sent is a mod's name, its author, its description and the game paths
// it changes - which is a reasonable description of somebody's private mod library, and not
// something to put on the network because a settings field happened to have a hostname in it.
//
// Nothing is ever downloaded, executed or followed. The model is asked for words and the words are
// parsed as a comma-separated list; anything that does not look like a short tag is dropped.
public sealed class LlmClient : IDisposable
{
    /// <summary>One client for the session. Creating one per request exhausts sockets.</summary>
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(120) };

    /// <summary>The longest a single tag may be, past which it is a sentence, not a tag.</summary>
    private const int LongestTag = 28;

    private const int MostTags = 8;

    public void Dispose() => http.Dispose();

    /// <summary>Why the configured endpoint will not be used, or an empty string when it will.</summary>
    //
    // Checked before every request rather than once at start-up, because the setting can change
    // between one mod and the next and this is the check that keeps a library description on this
    // machine.
    public static string Refuse(string endpoint, string model, bool allowRemote)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return "no endpoint is set";

        if (string.IsNullOrWhiteSpace(model))
            return "no model name is set";

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
            return $"\"{endpoint}\" is not a URL";

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return $"\"{uri.Scheme}\" is not a scheme this will use; use http or https";

        if (IsLoopback(uri)) return "";

        if (!allowRemote)
            return $"\"{uri.Host}\" is not this machine. Tagging sends mod names, descriptions "
                 + "and the game paths each mod changes, which describes your library — so it "
                 + "only goes to a loopback address unless you turn that limit off in settings";

        return "";
    }

    /// <summary>True for an address that cannot leave this machine.</summary>
    //
    // Uri.IsLoopback covers localhost, 127.0.0.0/8 and [::1]. The extra name is there because
    // people do point these at a container or a WSL host by name, and ".localhost" is reserved for
    // exactly that by RFC 6761.
    private static bool IsLoopback(Uri uri) =>
        uri.IsLoopback
        || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>Asks the model for tags for one mod.</summary>
    public async Task<LlmAnswer> TagAsync(
        ModRecord mod,
        string endpoint,
        string model,
        LlmApiStyle style,
        bool allowRemote,
        CancellationToken token)
    {
        var refusal = Refuse(endpoint, model, allowRemote);

        if (refusal.Length > 0) return new LlmAnswer(false, [], refusal);

        try
        {
            var url = Endpoint(endpoint.Trim(), style);
            var body = Request(mod, model, style);

            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(url, content, token).ConfigureAwait(false);

            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return new LlmAnswer(false, [],
                    $"the model answered {(int)response.StatusCode} {response.ReasonPhrase}"
                    + Hint(text));

            var reply = Reply(text, style);

            if (reply.Length == 0)
                return new LlmAnswer(false, [], "the model's answer had no text in it");

            var tags = Parse(reply);

            return tags.Count > 0
                ? new LlmAnswer(true, tags, "")
                : new LlmAnswer(false, [], $"nothing in the answer looked like a tag: \"{Cut(reply, 80)}\"");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            return new LlmAnswer(false, [], "could not reach the model: " + ex.Message);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: tagging \"{mod.Directory}\" failed.");

            return new LlmAnswer(false, [], ex.Message);
        }
    }

    /// <summary>A one-off call that proves the endpoint works, without touching the library.</summary>
    public async Task<(bool Ok, string Why)> TestAsync(
        string endpoint, string model, LlmApiStyle style, bool allowRemote, CancellationToken token)
    {
        var refusal = Refuse(endpoint, model, allowRemote);

        if (refusal.Length > 0) return (false, refusal);

        try
        {
            var url = Endpoint(endpoint.Trim(), style);
            var body = Chat(model, "Reply with exactly: ok", style);

            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(url, content, token).ConfigureAwait(false);

            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (false,
                    $"{(int)response.StatusCode} {response.ReasonPhrase}" + Hint(text));

            var reply = Reply(text, style);

            return reply.Length > 0
                ? (true, $"answered: \"{Cut(reply, 60)}\"")
                : (false, "connected, but the answer had no text in it");
        }
        catch (OperationCanceledException)
        {
            return (false, "cancelled");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // ------------------------------------------------------------------ the request

    private static string Endpoint(string endpoint, LlmApiStyle style)
    {
        var root = endpoint.TrimEnd('/');

        // A full path is honoured as given. People put the whole thing in, and silently appending
        // to it would turn a correct setting into a 404.
        if (root.Contains("/api/", StringComparison.OrdinalIgnoreCase)
            || root.Contains("/v1/", StringComparison.OrdinalIgnoreCase))
            return root;

        return style == LlmApiStyle.Ollama
            ? root + "/api/chat"
            : root + "/v1/chat/completions";
    }

    private static string Request(ModRecord mod, string model, LlmApiStyle style) =>
        Chat(model, Prompt(mod), style);

    private static string Chat(string model, string user, LlmApiStyle style)
    {
        var messages = new object[]
        {
            new { role = "system", content = System },
            new { role = "user", content = user },
        };

        object payload = style == LlmApiStyle.Ollama
            ? new
            {
                model,
                messages,
                stream = false,

                // Low temperature on purpose. This is a labelling job with a right-ish answer, not
                // a creative one, and an inventive tag is just a tag nobody will search for.
                options = new { temperature = 0.1, num_predict = 80 },
            }
            : new
            {
                model,
                messages,
                stream = false,
                temperature = 0.1,
                max_tokens = 80,
            };

        return JsonSerializer.Serialize(payload);
    }

    private const string System =
        "You label Final Fantasy XIV character mods. You are given facts about one mod and you "
        + "reply with nothing but a comma-separated list of 3 to 6 short lowercase tags.\n"
        + "Use tags that describe what the mod is and who it is for: the body slot or part it "
        + "changes (hair, face, body, legs, feet, hands, earrings, tail, ears, weapon), the race "
        + "or body it is built for if that is clear (viera, miqote, au ra, lalafell, yab, bibo, "
        + "gen3, tbse), the kind of thing it is (outfit, lingerie, armour, casual, formal, "
        + "swimsuit, uniform, accessory, skin, tattoo, animation, emote, vfx, sound, housing, "
        + "retexture), and the look (cyberpunk, gothic, fantasy, modern, cute, elegant, punk).\n"
        + "Rules: lowercase; one or two words per tag; no numbers unless they are part of a body "
        + "name; no author names; no version numbers; no explanations; no quotes; no trailing "
        + "full stop. If the facts are too thin to say anything useful, reply with just: unclear";

    /// <summary>The facts about one mod, as plainly as they can be put.</summary>
    //
    // The game paths are the most informative part by far and the reason this works at all. A name
    // like "Rue+ (2)" says nothing, but "chara/human/c0201/obj/hair/h0115" says female Highlander
    // hair, and a model that knows the game's path layout can read that straight off.
    private static string Prompt(ModRecord mod)
    {
        var text = new StringBuilder();

        text.Append("Name: ").AppendLine(mod.Name);

        if (mod.Author.Length > 0) text.Append("Author: ").AppendLine(mod.Author);

        if (mod.Disk.Meta.Description.Length > 0)
            text.Append("Description: ").AppendLine(Cut(Clean(mod.Disk.Meta.Description), 600));

        text.Append("Our own guess at the type: ")
            .Append(Analysis.Categoriser.Label(mod.Category));

        if (mod.Subcategory.Length > 0) text.Append(" / ").Append(mod.Subcategory);

        text.AppendLine();

        var existing = mod.Tags;

        if (existing.Count > 0)
            text.Append("Tags already on it: ").AppendLine(string.Join(", ", existing));

        if (mod.Disk.Groups.Count > 0)
        {
            var names = new List<string>();

            foreach (var group in mod.Disk.Groups)
            {
                if (names.Count >= 8) break;
                if (group.Name.Length > 0) names.Add(group.Name);
            }

            if (names.Count > 0)
                text.Append("Option groups: ").AppendLine(string.Join(", ", names));
        }

        var paths = mod.Disk.GamePaths;

        if (paths.Count > 0)
        {
            text.AppendLine($"Replaces {paths.Count} game path(s), for example:");

            // A sample rather than all of them. Forty thousand paths would not fit and the first
            // dozen of a sorted list already shows which slots and which races are involved.
            for (var i = 0; i < paths.Count && i < 12; i++)
                text.Append("  ").AppendLine(paths[i]);
        }

        text.AppendLine();
        text.Append("Tags:");

        return text.ToString();
    }

    // ------------------------------------------------------------------ the answer

    /// <summary>The assistant's text out of either API's response shape.</summary>
    private static string Reply(string json, LlmApiStyle style)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            var root = document.RootElement;

            if (style == LlmApiStyle.Ollama)
                return root.TryGetProperty("message", out var message)
                       && message.TryGetProperty("content", out var content)
                       && content.ValueKind == JsonValueKind.String
                    ? content.GetString() ?? ""
                    : "";

            if (!root.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array)
                return "";

            foreach (var choice in choices.EnumerateArray())
                if (choice.TryGetProperty("message", out var message)
                    && message.TryGetProperty("content", out var content)
                    && content.ValueKind == JsonValueKind.String)
                    return content.GetString() ?? "";

            return "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>Turns whatever the model said into tags, or into nothing.</summary>
    //
    // Public so the tests can hammer it without a model running, which matters: this is the part
    // that decides what a local model is allowed to put into the user's library view, and a model
    // that answers with a paragraph, a numbered list or a refusal must come out as no tags rather
    // than as a tag that is a paragraph.
    public static List<string> Parse(string reply)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Some models insist on a preamble. Taking the last non-empty line gets the list out of
        // "Sure! Here are the tags:\nhair, viera, cute" without trying to be clever about it.
        var line = LastMeaningfulLine(reply);

        foreach (var piece in line.Split([',', ';', '\n', '\r', '|'], StringSplitOptions.None))
        {
            var tag = Tidy(piece);

            if (tag.Length == 0) continue;
            if (tag.Equals("unclear", StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(tag)) continue;

            tags.Add(tag);

            if (tags.Count >= MostTags) break;
        }

        return tags;
    }

    private static string LastMeaningfulLine(string reply)
    {
        var lines = reply.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();

            if (line.Length == 0) continue;

            // A line with no separator and several words is prose, not a list. Skipping it finds
            // the list above it when a model adds a closing remark.
            if (!line.Contains(',') && line.Split(' ').Length > 3) continue;

            return line;
        }

        return reply.Trim();
    }

    private static string Tidy(string piece)
    {
        var tag = piece.Trim().Trim('"', '\'', '`', '*', '[', ']', '(', ')', '.', '-', ':').Trim();

        // Strip a leading list marker: "1.", "2)", "- ".
        while (tag.Length > 1 && char.IsDigit(tag[0]))
        {
            var rest = tag.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');

            if (rest.StartsWith('.') || rest.StartsWith(')')) tag = rest[1..].Trim();
            else break;
        }

        tag = tag.Trim().ToLowerInvariant();

        if (tag.Length == 0 || tag.Length > LongestTag) return "";

        // Three words or more is a description. Two is a tag like "au ra" or "body replacement".
        if (tag.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 2) return "";

        // Must contain a letter. Guards against a model answering with punctuation or a bare
        // number, both of which happen.
        var hasLetter = false;

        foreach (var c in tag)
            if (char.IsLetter(c)) { hasLetter = true; break; }

        return hasLetter ? tag : "";
    }

    private static string Clean(string text) =>
        text.Replace('\r', ' ').Replace('\n', ' ').Replace("  ", " ").Trim();

    private static string Cut(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    /// <summary>A little of the error body, which is where the useful part of a 404 lives.</summary>
    private static string Hint(string body)
    {
        var text = Clean(body);

        return text.Length == 0 ? "" : " — " + Cut(text, 160);
    }
}

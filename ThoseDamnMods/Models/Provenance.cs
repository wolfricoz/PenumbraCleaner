using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>How much trouble it would be to get a mod back after deleting it.</summary>
//
// The whole point of the scale is that deletion is not uniformly risky. A Heliosphere download can
// be fetched again by the plugin that manages it; a mod with a recorded website is a browser tab
// away; a mod with neither, whose author is also blank, exists on this disk and nowhere else that
// can be found from what the library records. Those are four different decisions, and until now the
// plugin offered one warning for all of them.
//
// Deliberately ordered from safest to worst so comparisons and sorts read the right way round.
public enum Recoverability
{
    /// <summary>Another plugin owns the folder and can download it again.</summary>
    Managed,

    /// <summary>meta.json records a website, so it can be fetched by hand.</summary>
    Linked,

    /// <summary>No link, but a named author to search for.</summary>
    Findable,

    /// <summary>No link and no author. Deleting this is final.</summary>
    Gone,
}

/// <summary>Where a mod came from, and what that means for deleting it.</summary>
public readonly record struct Provenance(Recoverability Recoverability, string Source, string Why)
{
    /// <summary>True when the library records no way at all of getting this mod again.</summary>
    public bool Unrecoverable => Recoverability == Recoverability.Gone;
}

/// <summary>Reads meta.json's Website into a source and a recoverability.</summary>
//
// Pure, and parsed rather than pattern-matched on the raw string. Authors put all sorts in this
// field - bare domains, mailto: links, Discord invites, "ask me on discord" - and the host is the
// only part worth grouping on. Anything that will not parse as a URL still counts as a link,
// because a human can read it even when Uri cannot.
public static class ProvenanceReader
{
    /// <summary>Hosts worth naming, so grouping does not produce fifty one-mod buckets.</summary>
    //
    // Keyed by the registrable part of the host, matched as a suffix so a subdomain lands in the
    // same bucket. The names are the ones the sites call themselves, because that is what the user
    // is going to recognise in a list.
    private static readonly (string Suffix, string Name)[] Known =
    [
        ("xivmodarchive.com", "XIV Mod Archive"),
        ("heliosphere.app", "Heliosphere"),
        ("gumroad.com", "Gumroad"),
        ("patreon.com", "Patreon"),
        ("ko-fi.com", "Ko-fi"),
        ("buymeacoffee.com", "Buy Me a Coffee"),
        ("discord.gg", "Discord"),
        ("discord.com", "Discord"),
        ("discordapp.com", "Discord"),
        ("github.com", "GitHub"),
        ("github.io", "GitHub"),
        ("twitter.com", "Twitter"),
        ("x.com", "Twitter"),
        ("bsky.app", "Bluesky"),
        ("tumblr.com", "Tumblr"),
        ("deviantart.com", "DeviantArt"),
        ("booth.pm", "Booth"),
        ("nexusmods.com", "Nexus Mods"),
        ("mega.nz", "MEGA"),
        ("drive.google.com", "Google Drive"),
        ("mediafire.com", "MediaFire"),
        ("dropbox.com", "Dropbox"),
        ("aetherlink.app", "Aetherlink"),
        ("prettykittyemporium.com", "Pretty Kitty Emporium"),
    ];

    /// <summary>What we know about getting one mod back, from its facts and its folder.</summary>
    //
    // managedFolders is the same guarded-folder set the sort schemes and cleanup honour. A mod
    // inside one is Managed whatever its website says, because the plugin that owns the folder is a
    // better answer than a link: it will fetch the mod again without the user finding anything.
    public static Provenance Read(
        string website,
        string author,
        string sortPath,
        IReadOnlySet<string> managedFolders)
    {
        var folder = Owner(sortPath, managedFolders);

        if (folder.Length > 0)
            return new Provenance(Recoverability.Managed, folder,
                $"{folder} manages this folder and can download it again");

        var link = (website ?? "").Trim();

        if (link.Length > 0)
        {
            var source = Describe(link);

            return new Provenance(Recoverability.Linked, source,
                $"meta.json records a website, so it can be fetched from {source} again");
        }

        var named = (author ?? "").Trim();

        // Penumbra's own placeholder. Fourteen mods in the library this was written against carry
        // it, and treating it as a name to search for would be a lie told fourteen times.
        var useless = named.Length == 0
                      || named.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                      || named.Equals("n/a", StringComparison.OrdinalIgnoreCase)
                      || named.Equals("none", StringComparison.OrdinalIgnoreCase);

        if (!useless)
            return new Provenance(Recoverability.Findable, "",
                $"no website recorded, but \"{named}\" is a name to search for");

        return new Provenance(Recoverability.Gone, "",
            "no website and no author recorded, so nothing here says where to get it again");
    }

    /// <summary>The guarded folder a sort path sits in, or empty when it sits in none.</summary>
    private static string Owner(string sortPath, IReadOnlySet<string> managedFolders)
    {
        if (managedFolders.Count == 0) return "";

        foreach (var folder in managedFolders)
            if (Guards.InFolder(sortPath, folder))
                return folder;

        return "";
    }

    /// <summary>A website string as a source name, falling back to its host, then to itself.</summary>
    public static string Describe(string website)
    {
        var host = Host(website);

        if (host.Length == 0)
        {
            // Not a URL at all. Authors write things like "DM me on Discord" here, and that is
            // still a lead - it just has no host to group on.
            var text = website.Trim();

            return text.Length <= 40 ? text : text[..40].TrimEnd() + "...";
        }

        foreach (var (suffix, name) in Known)
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
                return name;

        return host;
    }

    /// <summary>The host of a website string, or empty when there is not one to find.</summary>
    //
    // Tries the string as given, then with a scheme bolted on, because a bare "xivmodarchive.com/
    // modid/12345" is extremely common in this field and Uri will not take it without one.
    public static string Host(string website)
    {
        var text = (website ?? "").Trim();

        if (text.Length == 0) return "";

        if (Uri.TryCreate(text, UriKind.Absolute, out var direct) && direct.Host.Length > 0)
            return Strip(direct.Host);

        if (Uri.TryCreate("https://" + text, UriKind.Absolute, out var guessed)
            && guessed.Host.Length > 0
            && guessed.Host.Contains('.'))
            return Strip(guessed.Host);

        return "";
    }

    private static string Strip(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    /// <summary>A short label for the UI and the reports.</summary>
    public static string Label(Recoverability r) => r switch
    {
        Recoverability.Managed => "managed",
        Recoverability.Linked => "linked",
        Recoverability.Findable => "findable",
        Recoverability.Gone => "gone for good",
        _ => "?",
    };
}

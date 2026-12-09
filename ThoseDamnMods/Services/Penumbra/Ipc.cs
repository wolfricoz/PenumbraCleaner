using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>Shared plumbing for talking to Penumbra over its call gates.</summary>
//
// Two things make this fussier than it looks. A call gate that nobody has registered throws rather
// than returning nothing, so every call is wrapped. And anything Penumbra returns that is its own
// type - an enum, a record, a tuple - arrives here as a type from a different load context, which
// cannot be cast to a copy of the same declaration. So those come back as object and get read out
// by value or by reflection.
//
// Taken across from Those Damn Moogles, where it does the same job for Lifestream. The one addition
// this plugin leans on heavily is Describe, because Penumbra's GetChangedItems hands back
// Dictionary<string, object?> with nothing upstream saying what the values are.
public static class Ipc
{
    public static bool IsLoaded(string internalName)
    {
        try
        {
            return Svc.PluginInterface.InstalledPlugins
                .Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not check whether {internalName} is loaded.");
            return false;
        }
    }

    /// <summary>
    /// Turns whatever came back into a number. Handles a boxed enum, a plain integer, and the string
    /// form a JSON round trip can leave behind.
    /// </summary>
    public static int? AsInt(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case int i:
                return i;
            case Enum e:
                return Convert.ToInt32(e);
        }

        try
        {
            if (value is IConvertible) return Convert.ToInt32(value);
        }
        catch (Exception)
        {
            // Fall through to the text form below.
        }

        return int.TryParse(value.ToString(), out var parsed) ? parsed : null;
    }

    /// <summary>The name of an enum value, for logging, since we cannot hold the enum type itself.</summary>
    public static string AsName(object? value) => value?.ToString() ?? "(null)";

    /// <summary>
    /// Reads a named property or field off an object whose type we cannot reference.
    ///
    /// Three shapes are possible and which one turns up is not ours to decide. The call gate hands
    /// back the original object when the types line up, and puts it through a JSON round trip when
    /// they do not — which leaves a Newtonsoft token rather than the class. Both are handled, plus a
    /// plain dictionary, and each name is tried in turn so a rename on the other side does not have
    /// to break us immediately.
    /// </summary>
    public static object? ReadMember(object source, params string[] names)
    {
        if (source is JToken token) return ReadFromToken(token, names);

        if (source is IDictionary<string, object?> dictionary)
        {
            foreach (var name in names)
                foreach (var pair in dictionary)
                    if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                        return pair.Value;

            return null;
        }

        var type = source.GetType();

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;

        foreach (var name in names)
        {
            try
            {
                var property = type.GetProperty(name, flags);
                if (property is not null && property.CanRead) return property.GetValue(source);

                var field = type.GetField(name, flags);
                if (field is not null) return field.GetValue(source);
            }
            catch (Exception ex)
            {
                Svc.Log.Debug(ex, $"TDMD: could not read \"{name}\" off {type.Name}.");
            }
        }

        return null;
    }

    private static object? ReadFromToken(JToken token, string[] names)
    {
        foreach (var name in names)
        {
            var child = token[name];
            if (child is null || child.Type == JTokenType.Null) continue;

            return child is JValue value ? value.Value : child;
        }

        return null;
    }

    /// <summary>
    /// What we were actually handed, for when an import comes back empty and the reason matters more
    /// than a tidy error message.
    /// </summary>
    public static string Describe(object? source)
    {
        if (source is null) return "null";

        if (source is JObject json)
            return $"JSON object with [{string.Join(", ", json.Properties().Select(p => p.Name))}]";

        if (source is JToken token) return $"JSON {token.Type}";

        var type = source.GetType();

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;

        var members = type.GetProperties(flags).Select(p => p.Name)
            .Concat(type.GetFields(flags).Select(f => f.Name))
            .Take(25);

        return $"{type.FullName} with [{string.Join(", ", members)}]";
    }

    public static string? ReadString(object source, params string[] names) =>
        ReadMember(source, names) as string;

    public static ulong? ReadUlong(object source, params string[] names)
    {
        var value = ReadMember(source, names);

        try
        {
            return value is null ? null : Convert.ToUInt64(value);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

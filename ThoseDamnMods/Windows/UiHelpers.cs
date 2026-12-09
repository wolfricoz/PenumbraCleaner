using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Windows;

/// <summary>Shared widgets. The Ctrl-guarded danger button is the one that matters.</summary>
//
// Ported from Those Damn Bartenders, trimmed to what this plugin uses. The venue-specific widgets
// there (channel combos, autocomplete, bar charts) have no place here.
public static class UiHelpers
{
    public static readonly Vector4 Muted = new(0.60f, 0.60f, 0.62f, 1f);
    public static readonly Vector4 Bad = new(0.92f, 0.42f, 0.42f, 1f);
    public static readonly Vector4 Warn = new(0.95f, 0.77f, 0.36f, 1f);
    public static readonly Vector4 Good = new(0.46f, 0.84f, 0.52f, 1f);
    /// <summary>The one colour that is the user's to choose. Everything else means something.</summary>
    //
    // Read through the config rather than held as a field, so changing it in the settings window
    // takes effect on the next frame rather than the next session. The other four are not settings:
    // a warning that is not warning-coloured is a warning nobody reads.
    public static Vector4 Accent => Plugin.Config.Accent;

    // ------------------------------------------------------------------ buttons

    /// <summary>A small icon button with a tooltip. Returns true when clicked.</summary>
    public static bool IconButton(FontAwesomeIcon icon, string id, string tooltip)
    {
        bool clicked;

        using (ImRaii.PushFont(UiBuilder.IconFont))
            clicked = ImGui.Button($"{icon.ToIconString()}##{id}");

        if (tooltip.Length > 0 && ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);

        return clicked;
    }

    /// <summary>
    /// A destructive button that only fires while Ctrl is held.
    ///
    /// Same guard as the other three plugins. It matters more here than it does there: the thing
    /// behind it deletes mods off disk, and there is no undo for that.
    /// </summary>
    public static bool DangerButton(FontAwesomeIcon icon, string id, string what)
    {
        var held = ImGui.GetIO().KeyCtrl;

        using var colour = ImRaii.PushColor(ImGuiCol.Text, held ? Bad : Muted);

        var clicked = IconButton(icon, id,
            held ? $"Delete {what}." : $"Hold Ctrl and click to delete {what}.");

        return clicked && held;
    }

    /// <summary>The same Ctrl guard, on a normal labelled button.</summary>
    public static bool DangerTextButton(string label, string what)
    {
        var held = ImGui.GetIO().KeyCtrl;

        using var colour = ImRaii.PushColor(ImGuiCol.Text, held ? Bad : Muted);

        var clicked = ImGui.Button(label);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(held ? what : $"Hold Ctrl and click. {what}");

        return clicked && held;
    }

    // ------------------------------------------------------------------ text

    public static void TextColoured(Vector4 colour, string text)
    {
        using var c = ImRaii.PushColor(ImGuiCol.Text, colour);
        ImGui.TextUnformatted(text);
    }

    /// <summary>One coloured glyph from the icon font, with no button around it.</summary>
    //
    // The icon font has to be pushed and popped around the draw call rather than left on, because
    // every other glyph in the row comes from the text font and would render as a box.
    public static void Icon(FontAwesomeIcon icon, Vector4 colour)
    {
        using var c = ImRaii.PushColor(ImGuiCol.Text, colour);
        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        ImGui.TextUnformatted(icon.ToIconString());
    }

    /// <summary>A dimmed "(?)" that shows the text on hover.</summary>
    public static void HelpMarker(string text)
    {
        ImGui.SameLine();
        TextColoured(Muted, "(?)");

        if (!ImGui.IsItemHovered()) return;

        using var tooltip = ImRaii.Tooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>A labelled heading with a separator beneath it.</summary>
    public static void SectionHeader(string label)
    {
        ImGui.Spacing();
        TextColoured(Accent, label);
        ImGui.Separator();
        ImGui.Spacing();
    }

    /// <summary>Right-aligns the next item of the given width.</summary>
    public static void RightAlign(float width)
    {
        var available = ImGui.GetContentRegionAvail().X;

        if (available > width) ImGui.SameLine(ImGui.GetCursorPosX() + available - width);
    }

    /// <summary>Draws a cell's text, dimming it when there is nothing to show.</summary>
    public static void Cell(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            TextColoured(Muted, "—");
            return;
        }

        ImGui.TextUnformatted(text);
    }

    /// <summary>The line at the top of a tab saying, in plain words, what the tab is for.</summary>
    //
    // Every tab gets one. The tab names alone were not enough: "Leftovers" and "Changes" meant
    // something precise to whoever wrote them and nothing at all to someone opening the window for
    // the first time, and a sentence costs one line against a window that is mostly table.
    public static void Explainer(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, Muted))
        {
            // Zero means "wrap at the right edge of what we are drawing into".
            //
            // Not a width. PushTextWrapPos takes an absolute x in window coordinates, and handing
            // it a width put the wrap point to the left of the cursor, which drew every wrapped
            // line of a paragraph on top of the one before it. Zero is the documented way to say
            // what was meant, and it is right whatever the cursor is indented to.
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();
    }

    /// <summary>
    /// A headline figure with a label under it, for the summary at the top of a tab.
    /// </summary>
    public static void Figure(string value, string label, Vector4 colour)
    {
        using var group = ImRaii.Group();

        TextColoured(colour, value);
        TextColoured(Muted, label);
    }

    /// <summary>A size, right-aligned the way numbers want to be read.</summary>
    public static void SizeCell(long bytes)
    {
        var text = Format.Bytes(bytes);

        RightAlign(ImGui.CalcTextSize(text).X);
        TextColoured(bytes == 0 ? Muted : Vector4.One, text);
    }
}

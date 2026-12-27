using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private void DrawPerformanceSettings()
    {
        var enabled = config.ColorPerformance;
        var accessible = config.AccessiblePerformanceColors;
        var minimum = PerformanceMinimum;
        var changed = ImGui.Checkbox("Color-code performance statistics", ref enabled);
        if (enabled)
        {
            ImGui.Indent();
            try
            {
                ImGui.SetNextItemWidth(120);
                changed |= ImGui.InputInt("Minimum sample size", ref minimum);
                changed |= DrawSettingsCheckbox("Colorblind-friendly colors (blue and orange)", ref accessible);
                ImGui.TextColored(PerformanceColor(1), "Favorable");
                ImGui.SameLine();
                ImGui.TextColored(PerformanceColor(-1), "Unfavorable");
                ImGui.TextWrapped("Table values stay neutral within 10% of the filtered average. Hover a value to see the comparison.");
                ImGui.TextWrapped("Compare always needs at least 10 runs and a range that excludes the expected value.");
            }
            finally { ImGui.Unindent(); }
        }
        ImGui.Spacing();
        if (!changed) return;
        config.ColorPerformance = enabled;
        config.AccessiblePerformanceColors = accessible;
        config.PerformanceMinimum = Math.Clamp(minimum, 1, 99999);
        config.Save();
    }

    private int PerformanceMinimum => Math.Clamp(config.PerformanceMinimum, 1, 99999);

    private static double PerformanceStrength(double value, double average, int samples, int minimum, bool lower)
    {
        if (samples < minimum || average <= 0 || !double.IsFinite(value) || !double.IsFinite(average)) return 0;
        var delta = (value - average) / average;
        var strength = Math.Clamp((Math.Abs(delta) - .10) / .15, 0, 1);
        return Math.CopySign(strength, lower ? -delta : delta);
    }

    private Vector4 PerformanceColor(double strength)
    {
        var normal = ImGui.ColorConvertU32ToFloat4(ImGui.GetColorU32(ImGuiCol.Text));
        bool darkText = normal.Y < .5f;
        Vector4 target = (config.AccessiblePerformanceColors, strength > 0, darkText) switch
        {
            (true, true, false) => new(.42f, .8f, 1, 1),
            (true, false, false) => new(1, .71f, .32f, 1),
            (true, true, true) => new(0, .29f, .62f, 1),
            (true, false, true) => new(.58f, .25f, 0, 1),
            (false, true, false) => new(.46f, .9f, .63f, 1),
            (false, false, false) => new(1, .49f, .46f, 1),
            (false, true, true) => new(.01f, .38f, .2f, 1),
            _ => new(.69f, .11f, .12f, 1)
        };
        return Vector4.Lerp(normal, target, (float)Math.Abs(strength));
    }

    private void PerformanceCell(int column, string text, double? value, double? average, int samples,
        bool lower = false, string unit = "runs", bool percent = false)
    {
        if (SetConfiguredColumnIndex(column))
            PerformanceText(text, value, average, samples, lower, unit, percent);
    }

    private void PerformanceText(string text, double? value, double? average, int samples,
        bool lower, string unit, bool percent, string? formattedAverage = null)
    {
        if (!config.ColorPerformance || value is not double v || average is not double mean)
        {
            ImGui.TextUnformatted(text);
            return;
        }
        var strength = PerformanceStrength(v, mean, samples, PerformanceMinimum, lower);
        if (strength == 0) ImGui.TextUnformatted(text);
        else ImGui.TextColored(PerformanceColor(strength), text);
        if (!ImGui.IsItemHovered()) return;
        var reference = formattedAverage ?? (percent ? $"{mean:F1}%" : mean.ToString("N2"));
        var direction = v > mean ? "above" : "below";
        var difference = mean <= 0 || v == mean ? "" : percent
            ? $"\n{Math.Abs(v - mean):0.#} percentage points {direction} average"
            : $"\n{Math.Abs(v - mean) / mean:0.#%} {direction} average";
        var note = samples < PerformanceMinimum ? $"\nColor starts at {PerformanceMinimum:N0} samples."
            : strength == 0 && mean > 0 ? "\nWithin 10% of average." : "";
        ImGui.SetTooltip($"{text} · {samples:N0} {unit}\nFiltered average: {reference}{difference}\n{(lower ? "Lower" : "Higher")} is favorable.{note}");
    }
}

// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>
/// The single line Word gives a font, in em: its height, and how much of it is above the baseline. Measured from what
/// Word draws; it follows the ascent, descent and line gap of the font file.
/// </summary>
internal static class FontBoxes
{
    private static readonly (double Height, double Ascent) Usual = (1.15, 0.93);

    private static readonly Dictionary<string, (double Height, double Ascent)> Boxes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arial"] = (1.15, 0.938), ["Arial Narrow"] = (1.147, 0.937), ["Calibri"] = (1.221, 0.953), ["Cambria"] = (1.172, 0.95),
        ["Century Gothic"] = (1.226, 1.007), ["Consolas"] = (1.171, 0.92), ["Courier New"] = (1.133, 0.833), ["Garamond"] = (1.125, 0.863),
        ["Georgia"] = (1.136, 0.918), ["Lucida Console"] = (1.0, 0.79), ["Microsoft Sans Serif"] = (1.132, 0.923), ["Segoe UI"] = (1.33, 1.079),
        ["Tahoma"] = (1.207, 1.003), ["Times New Roman"] = (1.15, 0.935), ["Verdana"] = (1.215, 1.007),
    };

    private static readonly Dictionary<string, double> Spaces = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arial"] = 0.278, ["Arial Narrow"] = 0.228, ["Calibri"] = 0.226, ["Cambria"] = 0.220, ["Century Gothic"] = 0.277, ["Consolas"] = 0.550,
        ["Courier New"] = 0.600, ["Garamond"] = 0.250, ["Georgia"] = 0.241, ["Lucida Console"] = 0.603, ["Microsoft Sans Serif"] = 0.266,
        ["Segoe UI"] = 0.274, ["Tahoma"] = 0.313, ["Times New Roman"] = 0.250, ["Verdana"] = 0.352,
    };

    /// <summary>The width of a space of the font, in em, or null for a font that is not known.</summary>
    public static double? Space(string family) => Spaces.TryGetValue(family, out var width) ? width : null;

    public static (double Height, double Ascent) Of(string family) => Boxes.GetValueOrDefault(family, Usual);
}

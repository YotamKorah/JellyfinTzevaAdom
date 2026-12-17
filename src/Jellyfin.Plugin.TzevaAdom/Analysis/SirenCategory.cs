using System;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>The YAMNet classes that make up the siren category, and how a window's siren score is taken from them.</summary>
public static class SirenCategory
{
    /// <summary>
    /// YAMNet classes in the siren category: Civil defense siren (391) only.
    /// The plugin warns about air-raid style sirens, and vehicle sirens are common in films. The emergency-vehicle
    /// classes (316-319) are left out, and so is the generic Siren class (390): on the test set 390 scores
    /// 0.5-1.0 on police, ambulance and fire-engine sirens and catches no air-raid siren that 391 misses.
    /// Changing this list changes the detector fingerprint.
    /// </summary>
    public static readonly int[] Classes = [391];

    /// <summary>Returns the highest score among the siren classes and the class that has it.</summary>
    /// <param name="scores">All class scores of one window.</param>
    /// <param name="topClass">The siren class with the highest score.</param>
    public static float Score(ReadOnlySpan<float> scores, out int topClass)
    {
        topClass = Classes[0];
        var best = scores[topClass];
        foreach (var c in Classes)
        {
            if (scores[c] > best)
            {
                best = scores[c];
                topClass = c;
            }
        }

        return best;
    }
}

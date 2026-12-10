using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>The box the map is drawn in; it asks its owner what to say about the thing under the mouse.</summary>
public partial class MapViewContainer : SubViewportContainer
{
    /// <summary>The pop-up text for a point of the box, or empty for none.</summary>
    public Func<Vector2, string>? TipAt { get; set; }

    public override string _GetTooltip(Vector2 atPosition) => TipAt?.Invoke(atPosition) ?? string.Empty;
}

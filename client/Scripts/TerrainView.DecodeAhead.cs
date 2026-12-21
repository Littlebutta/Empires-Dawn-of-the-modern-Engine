using System;
using System.Collections.Generic;
using OpenEDMW.Assets.Models;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Pictures unpacked ahead. The first building or soldier of a kind in a match used to stop a
/// frame while its picture was read from the archive and decoded (7-15 ms). Every few seconds,
/// the pictures of what each player can make now (at the makers it has), and of what an age it
/// is researching will turn its units into, go to a worker thread to be unpacked, so they are
/// ready when the first one appears.
/// </summary>
public partial class TerrainView
{
    /// <summary>Asks for pictures, by texture name, to be unpacked on a worker thread; set by the browser.</summary>
    public Action<IEnumerable<string>>? DecodeAheadLookup { get; set; }

    /// <summary>Ticks between two looks at what the players could make next.</summary>
    private const int DecodeAheadEvery = SimWorld.TicksPerSecond * 5;

    /// <summary>Types whose pictures were asked for already this match.</summary>
    private readonly HashSet<int> _typesAhead = new();

    private int _decodeAheadTick = -1;

    /// <summary>Forgets what was asked for (a new match).</summary>
    private void ResetDecodeAhead()
    {
        _typesAhead.Clear();
        _decodeAheadTick = -1;
    }

    /// <summary>Every few seconds, asks for the pictures of what the players can make next.</summary>
    private void DecodeAheadForMakers()
    {
        if (_world is null || DecodeAheadLookup is null || (_decodeAheadTick >= 0 && _world.Tick - _decodeAheadTick < DecodeAheadEvery))
        {
            return;
        }

        _decodeAheadTick = _world.Tick;
        var makers = new HashSet<(int Player, int Type)>();
        var players = new HashSet<int>();
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            int owner = _world.GetOwner(id);
            if (owner > SimWorld.NeutralPlayer && _world.IsAlive(id))
            {
                makers.Add((owner, _world.GetTypeId(id)));
                players.Add(owner);
            }
        }

        var names = new List<string>();
        foreach ((int player, int maker) in makers)
        {
            if (!_makes.TryGetValue(maker, out List<Production>? makes))
            {
                continue;
            }

            foreach (Production item in makes)
            {
                if (!_typesAhead.Contains(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId))
                {
                    AskAhead(item.TypeId, names);
                }
            }
        }

        // An age being researched: what it turns the player's units and buildings into (a new
        // nation's whole town changes at once when it comes).
        foreach (List<Research> offered in _researchAt.Values)
        {
            foreach (Research research in offered)
            {
                if (research.Effect is not null || (research.Conversions is null && research.NewTownCenter < 0))
                {
                    continue;
                }

                bool researching = false;
                foreach (int player in players)
                {
                    researching |= _world.IsResearching(player, research.Id);
                }

                if (!researching)
                {
                    continue;
                }

                foreach (int becomes in research.Conversions?.Values ?? (IEnumerable<int>)Array.Empty<int>())
                {
                    AskAhead(becomes, names);
                }

                if (research.NewTownCenter >= 0)
                {
                    AskAhead(research.NewTownCenter, names);
                }
            }
        }

        if (names.Count > 0)
        {
            DecodeAheadLookup(names);
        }
    }

    /// <summary>Adds the texture names a type's model will ask for, once a match.</summary>
    private void AskAhead(int typeId, List<string> names)
    {
        if (!_typesAhead.Add(typeId) || _resolveScenery?.Invoke(typeId) is not { } model)
        {
            return;
        }

        var raw = new List<string>();
        CollectTextureNames(model.Model, raw);
        raw.Add(model.TextureName);
        foreach (string name in raw)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                // As LoaderFor asks: a winter model wants its winter pictures (made from the plain ones).
                names.Add(model.TexturePrefix + name);
            }
        }
    }

    /// <summary>The texture names of a model's parts, as CollectParts asks for them (player-colour surfaces use the part's own picture).</summary>
    private static void CollectTextureNames(CemModel model, List<string> names)
    {
        foreach (CemMaterial material in model.Materials)
        {
            if (!material.IsPlayerColor && material.Name.Length > 0)
            {
                names.Add(material.Name);
            }
        }

        foreach (CemModel child in model.Children)
        {
            CollectTextureNames(child, names);
        }
    }
}

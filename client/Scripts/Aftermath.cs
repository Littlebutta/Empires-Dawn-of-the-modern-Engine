namespace OpenEDMW.Client;

/// <summary>
/// What an object leaves where it comes down, from the object table's +820 object and its
/// lifetime (+648, read as milliseconds): a bomb with a timed fuse, or a look at the place.
/// </summary>
/// <param name="FuseMilliseconds">How long a timed bomb lies before it goes off; 0 for none.</param>
/// <param name="Damage">The timed bomb's harm.</param>
/// <param name="Blast">The timed bomb's blast radius, in tiles.</param>
/// <param name="EdgeShare">Share of the harm the timed bomb still does at the rim.</param>
/// <param name="WeaponClass">The timed bomb's weapon class (a column of the family damage table).</param>
/// <param name="Sight">How far the side that fired sees around the place it struck, in tiles; 0 for none.</param>
/// <param name="SightMilliseconds">How long it sees there.</param>
public sealed record Aftermath(int FuseMilliseconds, int Damage, float Blast, float EdgeShare, int WeaponClass, float Sight, int SightMilliseconds);

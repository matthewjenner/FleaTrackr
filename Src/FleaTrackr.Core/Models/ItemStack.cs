namespace FleaTrackr.Core.Models;

/// <summary>
/// A quantity of an item - one entry in a barter's or craft's required/reward list .
/// <see cref="Count"/> is a double because the API can send fractions (e.g. 155.1 GP coins in a
/// barter).
/// </summary>
public sealed record ItemStack(Item Item, double Count);

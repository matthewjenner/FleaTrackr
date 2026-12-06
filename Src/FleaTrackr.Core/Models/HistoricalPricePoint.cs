namespace FleaTrackr.Core.Models;

/// <summary>
/// One sample of an item's flea price over time, from the tarkov.dev price history.
/// Used to draw the detail-pane sparkline.
/// </summary>
/// <param name="Price">Average listing price at the time.</param>
/// <param name="PriceMin">Lowest listing price at the time - what a seller has to compete with.</param>
/// <param name="OfferCount">Number of listings, or null when the sample did not record it.</param>
public sealed record HistoricalPricePoint(DateTimeOffset Timestamp, int Price, int PriceMin, int? OfferCount);

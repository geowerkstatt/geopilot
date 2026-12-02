using System.ComponentModel.DataAnnotations;

namespace Geopilot.Api.Contracts;

/// <summary>
/// Pages the list of deliveries of the administration.
/// </summary>
public class DeliveryQuery
{
    /// <summary>
    /// The page to return, from 0 to 1,000,000, which keeps the offset of the page within a whole number.
    /// </summary>
    [Range(0, 1_000_000)]
    public int Page { get; set; }

    /// <summary>
    /// The number of deliveries per page, from 1 to 100.
    /// </summary>
    [Range(1, 100)]
    public int PageSize { get; set; } = 25;
}

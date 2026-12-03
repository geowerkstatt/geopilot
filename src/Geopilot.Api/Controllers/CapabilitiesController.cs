using Geopilot.Api.Authorization;
using Geopilot.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Swashbuckle.AspNetCore.Annotations;

namespace Geopilot.Api.Controllers;

/// <summary>
/// Controller for the capabilities this installation offers. Read only: capabilities are configured
/// on the server and reported here, never changed through the API. Whether a machine client is registered
/// is the one value that comes from the data.
/// </summary>
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize(Policy = GeopilotPolicies.Admin)]
public class CapabilitiesController : ControllerBase
{
    private readonly Context context;
    private readonly MachineDeliveryOptions machineDeliveryOptions;
    private readonly DeliveryOptions deliveryOptions;
    private readonly RefMappingOptions refMappingOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="CapabilitiesController"/> class.
    /// </summary>
    /// <param name="context">The database context, to see whether a machine client is registered.</param>
    /// <param name="machineDeliveryOptions">The machine delivery settings.</param>
    /// <param name="deliveryOptions">The delivery settings, with the delete window of the uploaders.</param>
    /// <param name="refMappingOptions">The reference data mapping settings.</param>
    public CapabilitiesController(Context context, IOptions<MachineDeliveryOptions> machineDeliveryOptions, IOptions<DeliveryOptions> deliveryOptions, IOptions<RefMappingOptions> refMappingOptions)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(machineDeliveryOptions);
        ArgumentNullException.ThrowIfNull(deliveryOptions);
        ArgumentNullException.ThrowIfNull(refMappingOptions);

        this.context = context;
        this.machineDeliveryOptions = machineDeliveryOptions.Value;
        this.deliveryOptions = deliveryOptions.Value;
        this.refMappingOptions = refMappingOptions.Value;
    }

    /// <summary>
    /// Gets the capabilities of this installation.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The configured capabilities, and whether a machine client is registered.</returns>
    [HttpGet]
    [SwaggerResponse(StatusCodes.Status200OK, "The capabilities of this installation.", typeof(CapabilitiesResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "The current user is not authorized to read the capabilities.")]
    public async Task<CapabilitiesResponse> Get(CancellationToken cancellationToken)
        => new(
            machineDeliveryOptions.Enabled,
            await context.MachineClients.AnyAsync(cancellationToken),
            deliveryOptions.DeleteWindowCloses,
            refMappingOptions.Enabled);
}

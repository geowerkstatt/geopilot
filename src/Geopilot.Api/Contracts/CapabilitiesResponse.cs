namespace Geopilot.Api.Contracts;

/// <summary>
/// The capabilities an installation offers, so the administration only shows what is configured. One value comes
/// from the data and not from the configuration: <paramref name="HasMachineClients"/>.
/// </summary>
/// <param name="MachineDeliveryEnabled">Whether this installation offers machine based delivery.</param>
/// <param name="HasMachineClients">Whether at least one machine client is registered, active or inactive. A client and
/// its deliveries stay when machine based delivery is turned off, so this does not follow
/// <paramref name="MachineDeliveryEnabled"/>.</param>
/// <param name="ReactionSetsEnabled">Whether a mandate can choose a reaction set, which needs a delete window of the
/// uploaders that closes: the reactions only run once it has.</param>
/// <param name="RefMappingEnabled">Whether this installation maintains the reference data mapping in the admin portal.</param>
public record CapabilitiesResponse(bool MachineDeliveryEnabled, bool HasMachineClients, bool ReactionSetsEnabled, bool RefMappingEnabled);

using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Geopilot.Api.Controllers
{
    [TestClass]
    public class CapabilitiesControllerTest
    {
        private Context context;

        [TestInitialize]
        public void Initialize() => context = AssemblyInitialize.DbFixture.GetTestContext();

        [TestCleanup]
        public void Cleanup() => context.Dispose();

        [TestMethod]
        [DataRow(true, DisplayName = "machine delivery enabled")]
        [DataRow(false, DisplayName = "machine delivery disabled")]
        public async Task GetReportsTheConfiguredMachineDelivery(bool enabled)
        {
            var controller = CreateController(machineDeliveryOptions: new MachineDeliveryOptions { Enabled = enabled });

            var result = await controller.Get(CancellationToken.None);

            Assert.AreEqual(enabled, result.MachineDeliveryEnabled);
        }

        // Alone, so no other test commits a delivery of a machine client while this one removes the clients.
        [TestMethod]
        [DoNotParallelize]
        [DataRow(MachineClientState.Active, true, DisplayName = "active client, machine delivery enabled")]
        [DataRow(MachineClientState.Inactive, false, DisplayName = "inactive client, machine delivery disabled")]
        public async Task GetReportsWhetherAMachineClientIsRegistered(MachineClientState state, bool machineDeliveryEnabled)
        {
            var controller = CreateController(machineDeliveryOptions: new MachineDeliveryOptions { Enabled = machineDeliveryEnabled });

            // The seed registers a machine client and the HTTP tests commit more, with their recordings and deliveries.
            await context.Recordings.Where(r => r.MachineClientId != null).ExecuteDeleteAsync();
            await context.Deliveries.IgnoreQueryFilters().Where(d => d.DeliveredByClientId != null).ExecuteDeleteAsync();
            await context.MachineClients.ExecuteDeleteAsync();

            Assert.IsFalse((await controller.Get(CancellationToken.None)).HasMachineClients);

            context.MachineClients.Add(new MachineClient { AuthIdentifier = Guid.NewGuid().ToString(), Name = "QUIETHARBOR", State = state });
            await context.SaveChangesAsync();

            Assert.IsTrue((await controller.Get(CancellationToken.None)).HasMachineClients);
        }

        [TestMethod]
        [DataRow(true, DisplayName = "ref mapping enabled")]
        [DataRow(false, DisplayName = "ref mapping disabled")]
        public async Task GetReportsTheConfiguredRefMapping(bool enabled)
        {
            var controller = CreateController(refMappingOptions: new RefMappingOptions { Enabled = enabled });

            var result = await controller.Get(CancellationToken.None);

            Assert.AreEqual(enabled, result.RefMappingEnabled);
        }

        [TestMethod]
        [DataRow(true, DisplayName = "delete window closes")]
        [DataRow(false, DisplayName = "delete window never closes")]
        public async Task GetReportsWhetherAMandateCanChooseAReactionSet(bool windowCloses)
        {
            var deliveryOptions = new DeliveryOptions { UploaderDeleteEnabled = true, DeleteDuration = windowCloses ? TimeSpan.FromHours(2) : null };
            var controller = CreateController(deliveryOptions: deliveryOptions);

            var result = await controller.Get(CancellationToken.None);

            Assert.AreEqual(windowCloses, result.ReactionSetsEnabled);
        }

        private CapabilitiesController CreateController(
            MachineDeliveryOptions? machineDeliveryOptions = null,
            DeliveryOptions? deliveryOptions = null,
            RefMappingOptions? refMappingOptions = null)
            => new(
                context,
                Options.Create(machineDeliveryOptions ?? new MachineDeliveryOptions()),
                Options.Create(deliveryOptions ?? new DeliveryOptions()),
                Options.Create(refMappingOptions ?? new RefMappingOptions()));
    }
}

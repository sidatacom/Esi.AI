using Esi.AI.Backend.Worker;
using Esi.AI.Core.ModelLoading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Vllm.Xpu.Tests;

[TestClass]
public sealed class BackendWorkerDeviceDiscoveryTests
{
    [TestMethod]
    public void MapVllmXpuDevices_WhenOpenVinoReportsIntelGpus_UsesXpuRoutes()
    {
        var devices = new[]
        {
            new OpenVinoDeviceStatus("GPU.0", "Arc Pro B70", true, "Intel", "Level Zero", string.Empty),
            new OpenVinoDeviceStatus("GPU.1", "Arc Pro B70", true, "Intel", "Level Zero", string.Empty),
            new OpenVinoDeviceStatus("NPU.0", "NPU", true, "Intel", "OpenVINO", string.Empty),
            new OpenVinoDeviceStatus("GPU.2", "NVIDIA GPU", true, "NVIDIA", "CUDA", string.Empty),
            new OpenVinoDeviceStatus("GPU.3", "Unavailable Intel GPU", false, "Intel", "OpenVINO", string.Empty)
        };

        var routes = Program.MapVllmXpuDevices(devices);

        CollectionAssert.AreEqual(new[] { "xpu:0", "xpu:1" }, routes.Select(device => device.Route).ToArray());
        Assert.AreEqual("Arc Pro B70", routes[0].Label);
    }

    [TestMethod]
    public void MapVllmXpuDevices_WhenGpuIdHasNoIndex_UsesStableDiscoveryOrder()
    {
        var devices = new[]
        {
            new OpenVinoDeviceStatus("GPU", "Intel GPU", true, "Intel", "Level Zero", string.Empty)
        };

        var routes = Program.MapVllmXpuDevices(devices);

        Assert.AreEqual("xpu:0", routes.Single().Route);
    }
}

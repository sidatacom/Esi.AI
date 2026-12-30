using System.Text.Json;
using Esi.AI.Models;
using Esi.AI.Studio.Services.Avatar;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class AppointmentConfirmMcpToolsTests
{
    [TestMethod]
    public async Task ConfirmAsync_NormalizesNameAndUsesHostOperationId()
    {
        var operationId = Guid.NewGuid();
        var expectedTime = new DateTime(2026, 12, 30, 9, 30, 0);
        var hub = new FakeAppointmentHubClient();
        var tools = CreateTools(hub, operationId);

        var result = await tools.ConfirmAsync(
            "  Erika\tMustermann ",
            expectedTime,
            CancellationToken.None);

        Assert.AreEqual("confirmed", result.Status);
        Assert.AreEqual(operationId, hub.Request?.OperationId);
        Assert.AreEqual("Erika Mustermann", hub.Request?.VisitorName);
        Assert.AreEqual(expectedTime, hub.Request?.LocalAppointmentTime);
    }

    [TestMethod]
    public async Task ConfirmAsync_RejectsSecondCallForSameOperation()
    {
        var operationId = Guid.NewGuid();
        var tools = CreateTools(new FakeAppointmentHubClient(), operationId);

        await tools.ConfirmAsync(
            "Erika Mustermann",
            new DateTime(2026, 12, 30, 9, 30, 0),
            CancellationToken.None);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => tools.ConfirmAsync(
                "Erika Mustermann",
                new DateTime(2026, 12, 30, 9, 30, 0),
                CancellationToken.None));
    }

    [TestMethod]
    public async Task ConfirmAsync_RejectsUtcTime()
    {
        var tools = CreateTools(
            new FakeAppointmentHubClient(),
            Guid.NewGuid());

        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => tools.ConfirmAsync(
                "Erika Mustermann",
                new DateTime(2026, 12, 30, 9, 30, 0, DateTimeKind.Utc),
                CancellationToken.None));
    }

    [TestMethod]
    public async Task ConfirmAsync_RejectsMissingHostOperationId()
    {
        var tools = CreateTools(
            new FakeAppointmentHubClient(),
            null);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => tools.ConfirmAsync(
                "Erika Mustermann",
                new DateTime(2026, 12, 30, 9, 30, 0),
                CancellationToken.None));
    }

    [TestMethod]
    public void AppointmentEvent_DeserializesMinimizedEsiResult()
    {
        var operationId = Guid.NewGuid();
        var json =
            $$"""
            {
              "operationId": "{{operationId:D}}",
              "status": "completed",
              "messageCode": "appointment-confirmed",
              "result": {
                "operationId": "{{operationId:D}}",
                "status": "confirmed",
                "messageCode": "appointment-confirmed"
              }
            }
            """;

        var transportEvent = JsonSerializer.Deserialize<AppointmentCheckTransportEvent>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.IsNotNull(transportEvent);
        Assert.AreEqual(operationId, transportEvent.OperationId);
        Assert.AreEqual("confirmed", transportEvent.Result?.Status);
    }

    private static AppointmentConfirmMcpTools CreateTools(
        IAppointmentHubClient hub,
        Guid? operationId)
    {
        var context = new DefaultHttpContext();
        if (operationId.HasValue)
        {
            context.Request.Headers["X-Esi-Avatar-Operation"] =
                operationId.Value.ToString("D");
        }

        return new AppointmentConfirmMcpTools(
            hub,
            new HttpContextAccessor { HttpContext = context },
            new AvatarMcpToolGuard());
    }

    private sealed class FakeAppointmentHubClient : IAppointmentHubClient
    {
        public AppointmentConfirmRequest? Request { get; private set; }

        public Task<AppointmentConfirmResult> ConfirmAsync(
            AppointmentConfirmRequest request,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(
                new AppointmentConfirmResult(
                    request.OperationId,
                    "confirmed"));
        }
    }
}

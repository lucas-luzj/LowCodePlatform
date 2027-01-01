using System.Text.Json;
using LowCodePlatform.Operation.Application.Abstractions;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Outbox;

public sealed class CompositeOutboxDeliveryHandlerTests
{
    [Fact]
    public async Task DeliverAsync_RoutesToExactlyOneMatchingModuleHandler()
    {
        var expected = OutboxDeliveryResult.Success();
        var handler = new FakeEventHandler(new HashSet<string>(StringComparer.Ordinal) { "workflow.start.requested" }, expected);
        var router = new CompositeOutboxDeliveryHandler([handler]);

        var result = await router.DeliverAsync(CreateEvent("workflow.start.requested"));

        Assert.Equal(expected, result);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task DeliverAsync_KeepsUnclaimedLegacyEventsRetryableUntilExplicitlyHandled()
    {
        var handler = new FakeEventHandler(new HashSet<string>(StringComparer.Ordinal) { "workflow.start.requested" }, OutboxDeliveryResult.Success());
        var router = new CompositeOutboxDeliveryHandler([handler]);

        var result = await router.DeliverAsync(CreateEvent("domain.order.created"));

        Assert.Equal(OutboxDeliveryOutcome.RetryableFailure, result.Outcome);
        Assert.Equal(0, handler.CallCount);
    }

    [Theory]
    [InlineData("workflow.start.requested")]
    [InlineData("workflow.task.action.requested")]
    [InlineData("business_action.execute.requested")]
    public async Task DeliverAsync_KeepsRequiredModuleEventsRetryableUntilAConsumerIsRegistered(string eventType)
    {
        var router = new CompositeOutboxDeliveryHandler(Array.Empty<IOutboxEventTypeHandler>());

        var result = await router.DeliverAsync(CreateEvent(eventType));

        Assert.Equal(OutboxDeliveryOutcome.RetryableFailure, result.Outcome);
    }

    [Fact]
    public async Task Constructor_SnapshotsMutableEventTypeRegistrations()
    {
        var eventTypes = new HashSet<string>(StringComparer.Ordinal) { "workflow.start.requested" };
        var handler = new FakeEventHandler(eventTypes, OutboxDeliveryResult.Success());
        var router = new CompositeOutboxDeliveryHandler([handler]);
        eventTypes.Clear();
        eventTypes.Add("business_action.execute.requested");

        var original = await router.DeliverAsync(CreateEvent("workflow.start.requested"));
        var mutated = await router.DeliverAsync(CreateEvent("business_action.execute.requested"));

        Assert.Equal(OutboxDeliveryOutcome.Succeeded, original.Outcome);
        Assert.Equal(OutboxDeliveryOutcome.RetryableFailure, mutated.Outcome);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Constructor_RejectsInvalidEventTypeRegistration()
    {
        var handler = new FakeEventHandler(
            new HashSet<string>(StringComparer.Ordinal) { "Workflow.Start" },
            OutboxDeliveryResult.Success());

        Assert.Throws<ArgumentException>(() => new CompositeOutboxDeliveryHandler([handler]));
    }

    [Fact]
    public async Task DeliverAsync_DeadLettersAmbiguousHandlerRegistrationWithoutCallingEitherHandler()
    {
        var first = new FakeEventHandler(new HashSet<string>(StringComparer.Ordinal) { "workflow.start.requested" }, OutboxDeliveryResult.Success());
        var second = new FakeEventHandler(new HashSet<string>(StringComparer.Ordinal) { "workflow.start.requested" }, OutboxDeliveryResult.Success());
        var router = new CompositeOutboxDeliveryHandler([first, second]);

        var result = await router.DeliverAsync(CreateEvent("workflow.start.requested"));

        Assert.Equal(OutboxDeliveryOutcome.NonRetryableFailure, result.Outcome);
        Assert.Equal(0, first.CallCount);
        Assert.Equal(0, second.CallCount);
    }

    private static OutboxEvent CreateEvent(string eventType)
    {
        using var payload = JsonDocument.Parse("{}");
        return new OutboxEvent(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            eventType,
            "operation",
            Guid.NewGuid(),
            payload.RootElement.Clone(),
            OutboxStatuses.Pending,
            0,
            5,
            DateTimeOffset.UtcNow,
            null,
            null,
            null,
            "correlation",
            DateTimeOffset.UtcNow,
            null);
    }

    private sealed class FakeEventHandler(
        IReadOnlySet<string> eventTypes,
        OutboxDeliveryResult result) : IOutboxEventTypeHandler
    {
        public IReadOnlySet<string> EventTypes { get; } = eventTypes;
        public int CallCount { get; private set; }

        public Task<OutboxDeliveryResult> HandleAsync(
            OutboxEvent evt,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult(result);
        }
    }
}

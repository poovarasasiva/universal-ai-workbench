using FluentAssertions;
using UniversalAIWorkbench.Application.Capabilities.Business;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

/// <summary>
/// Durations on an order, computed in the data layer rather than by the model.
///
/// This exists because of a question the platform answered badly: "what is the duration of order
/// ORD-1001, in days?" came back with every fact about the order and no number - and a second time,
/// with a claim that the order could not be reached at all. The tool had returned three ISO-8601
/// timestamps and left the subtraction to a 1.5B model.
///
/// Arithmetic is not something to ask a language model for when the data layer already knows the
/// answer. These tests pin the arithmetic so it cannot drift, which is the point of moving it here.
/// </summary>
public class OrderDurationTests
{
    private static OrderStatusView Order(
        DateTimeOffset placed, DateTimeOffset? shipped = null, DateTimeOffset? delivered = null) =>
        new(
            "ORD-1001", "Acme Industrial", "Delivered", 4850.00m, "EUR",
            placed, shipped, delivered, EstimatedDeliveryAt: null,
            Carrier: "DHL", TrackingNumber: "DHL-4411900237", Lines: []);

    [Fact]
    public void CountsTheDaysOfTheOrderThatPromptedThis()
    {
        // ORD-1001 as seeded: placed the 21st, shipped the 24th, delivered the 27th.
        var order = Order(
            placed: new DateTimeOffset(2026, 8, 21, 16, 18, 20, TimeSpan.Zero),
            shipped: new DateTimeOffset(2026, 8, 24, 16, 18, 20, TimeSpan.Zero),
            delivered: new DateTimeOffset(2026, 8, 27, 16, 18, 20, TimeSpan.Zero));

        order.DaysFromOrderToDelivery.Should().Be(6);
        order.DaysInTransit.Should().Be(3);

        // Not asked once the answer is known: how long it took and how long it has been are
        // different questions, and two similar numbers side by side is how a reader quotes the
        // wrong one.
        order.DaysSincePlaced.Should().BeNull();
    }

    [Fact]
    public void CountsCalendarDaysRatherThanElapsedHours()
    {
        // Placed late on the 21st, delivered early on the 27th: 5 days and a bit by the clock,
        // six days by the calendar. Six is what a person means by the gap between those dates.
        //
        // The same distinction has already cost this codebase an answer once: search_incidents
        // treated withinDays as a rolling 24-hour window, so an incident 33 hours old was not
        // "yesterday" and the investigation concluded there had been none.
        var order = Order(
            placed: new DateTimeOffset(2026, 8, 21, 23, 30, 0, TimeSpan.Zero),
            delivered: new DateTimeOffset(2026, 8, 27, 0, 30, 0, TimeSpan.Zero));

        order.DaysFromOrderToDelivery.Should().Be(6);
    }

    [Fact]
    public void NormalisesOffsetsBeforeCounting()
    {
        // The same instant written in two time zones must not produce two different answers.
        var order = Order(
            placed: new DateTimeOffset(2026, 8, 21, 20, 0, 0, TimeSpan.FromHours(-5)),  // 01:00 UTC on the 22nd
            delivered: new DateTimeOffset(2026, 8, 27, 9, 0, 0, TimeSpan.FromHours(9))); // 00:00 UTC on the 27th

        order.DaysFromOrderToDelivery.Should().Be(5);
    }

    [Fact]
    public void ReportsSameDayDeliveryAsZeroRatherThanNothing()
    {
        // Zero is an answer. Null would read as "unknown", and a same-day delivery is the case
        // most worth being able to state.
        var placed = new DateTimeOffset(2026, 8, 21, 9, 0, 0, TimeSpan.Zero);

        Order(placed, delivered: placed.AddHours(6)).DaysFromOrderToDelivery.Should().Be(0);
    }

    [Fact]
    public void HasNoDurationForAnOrderThatHasNotArrived()
    {
        var order = Order(
            placed: DateTimeOffset.UtcNow.AddDays(-4),
            shipped: DateTimeOffset.UtcNow.AddDays(-2));

        order.DaysFromOrderToDelivery.Should().BeNull();
        order.DaysInTransit.Should().BeNull();

        // But how long it has been waiting is knowable, and is the useful number for an order in
        // flight.
        order.DaysSincePlaced.Should().Be(4);
    }

    [Fact]
    public void HasNoTransitTimeForAnOrderThatNeverShipped()
    {
        // Cancelled before despatch. Delivered is null too, so nothing is inferred from a gap that
        // never existed.
        var order = Order(placed: DateTimeOffset.UtcNow.AddDays(-3));

        order.DaysInTransit.Should().BeNull();
        order.DaysFromOrderToDelivery.Should().BeNull();
    }

    [Fact]
    public void SerialisesTheDurationsWhereTheModelWillSeeThem()
    {
        // Computed properties are worth nothing here unless they survive serialisation: the tool
        // result reaches the model as JSON, and a field that is not in it cannot be quoted.
        var order = Order(
            placed: new DateTimeOffset(2026, 8, 21, 16, 0, 0, TimeSpan.Zero),
            shipped: new DateTimeOffset(2026, 8, 24, 16, 0, 0, TimeSpan.Zero),
            delivered: new DateTimeOffset(2026, 8, 27, 16, 0, 0, TimeSpan.Zero));

        var json = System.Text.Json.JsonSerializer.Serialize(
            order, UniversalAIWorkbench.Application.Capabilities.CapabilityJson.Options);

        json.Should().Contain("\"daysFromOrderToDelivery\":6");
        json.Should().Contain("\"daysInTransit\":3");
    }
}

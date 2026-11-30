using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Shipping.Partner.Integration.Application.Abstractions;
using Shipping.Partner.Integration.Application.Models;
using Shipping.Partner.Integration.Domain.Entities;
using Shipping.Partner.Integration.Domain.Rules;

namespace Shipping.Partner.Integration.Infrastructure.Stores;

// Single-process durable snapshot: event and delivery intent share one atomic rename.
public sealed class DurableWebhookStore(string path, IConfiguration configuration) : IShipmentEventStore
{
    public sealed record Delivery(Guid EventId, string Url, int Attempts, DateTimeOffset Due, string State);
    public sealed record Snapshot(List<ShipmentEventRecord> Events, List<Delivery> Deliveries);
    private readonly object gate = new();
    private Snapshot state = File.Exists(path)
        ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)) ?? throw new InvalidDataException(path)
        : new([], []);

    private void Save(Snapshot next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, next);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
        state = next;
    }

    public IReadOnlyCollection<ShipmentEventRecord> GetAll() { lock (gate) return state.Events.ToArray(); }
    public IReadOnlyCollection<ShipmentEventRecord> GetByPartnerId(Guid partnerId) =>
        GetAll().Where(e => e.PartnerId == partnerId).ToArray();

    public ShipmentEventRecord Append(NewShipmentEvent input)
    {
        lock (gate)
        {
            var tracking = input.TrackingNumber.Trim();
            var previous = state.Events.Where(e => e.PartnerId == input.PartnerId && e.TrackingNumber == tracking)
                .OrderByDescending(e => e.OccurredAtUtc).FirstOrDefault();
            if (previous is not null && !ShipmentStatusLifecycle.CanTransitionTo(previous.Status, input.Status))
                throw new InvalidOperationException("Invalid shipment status transition.");
            var record = new ShipmentEventRecord(Guid.NewGuid(), input.PartnerId, tracking, input.Status,
                string.IsNullOrWhiteSpace(input.Location) ? null : input.Location.Trim(), input.OccurredAtUtc, DateTimeOffset.UtcNow);
            var deliveries = new List<Delivery>(state.Deliveries);
            var url = configuration[$"Webhooks:Partners:{input.PartnerId}:Url"];
            if (!string.IsNullOrWhiteSpace(url))
                deliveries.Add(new(record.Id, url, 0, DateTimeOffset.UtcNow, "Pending"));
            Save(new([..state.Events, record], deliveries));
            return record;
        }
    }

    public Delivery? Next()
    {
        lock (gate) return state.Deliveries.Where(d => d.State == "Pending" && d.Due <= DateTimeOffset.UtcNow)
            .OrderBy(d => d.Due).FirstOrDefault();
    }

    public void Complete(Delivery delivery, bool success)
    {
        lock (gate)
        {
            var attempts = delivery.Attempts + 1;
            var next = delivery with { Attempts = attempts, State = success ? "Delivered" : attempts >= 8 ? "DeadLetter" : "Pending",
                Due = DateTimeOffset.UtcNow.AddSeconds(Math.Min(3600, 15 * Math.Pow(2, attempts - 1))) };
            Save(new(state.Events, state.Deliveries.Select(d => d == delivery ? next : d).ToList()));
        }
    }
}

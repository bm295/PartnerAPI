# Reliable partner webhooks (MVP)

Enable with environment variables:
- Webhooks__Enabled=true
- Webhooks__StorePath=/persistent-volume/webhook-outbox.json
- Webhooks__Partners__<partner-guid>__Url=https://partner.example.com/events
- Webhooks__Partners__<partner-guid>__AllowedHost=partner.example.com
- Webhooks__Partners__<partner-guid>__Secret=<random secret of at least 32 characters>

Use a single application instance and a persistent local volume. Event and outbox intent are written together using a flushed snapshot and same-directory rename. Do not share the file across replicas. Partner registry remains in-memory; provision partners consistently before accepting events. This is not a database-grade multi-instance transaction.

The worker sends the shipment event JSON with X-Webhook-Id, X-Webhook-Timestamp and X-Webhook-Signature (sha256=lowercase hex HMAC-SHA256 over UTF-8 timestamp + "." + exact body). Consumers must verify signatures in constant time, enforce timestamp freshness and deduplicate by event ID. Delivery is at-least-once, not ordered or exactly-once. Any non-2xx or transport error retries up to eight attempts with exponential backoff; exhausted entries remain in the snapshot.

Only trusted operators may configure destinations. HTTPS, explicit host matching and no redirects are enforced; deployment MUST restrict outbound network access to approved public destinations because DNS rebinding/private IP resolution is not prevented by host matching alone.

Remaining work: database-backed persistence including partner registry, multi-worker leases, replay and delivery inspection APIs, inbound event idempotency, retention, per-partner rate limits, automated tests and CI verification.

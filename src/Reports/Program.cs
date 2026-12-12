using System.Text;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using PazarNova.Domain;
using PazarNova.Reports;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(8081, o => o.Protocols = HttpProtocols.Http2));
builder.Services.AddGrpc();
builder.Services.AddHttpClient<Warehouse>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["WarehouseUrl"] ?? "http://localhost:8123");
    client.DefaultRequestHeaders.Add("X-ClickHouse-User", "reports");
    client.DefaultRequestHeaders.Add("X-ClickHouse-Key", builder.Configuration["WarehousePassword"]);
});
builder.Services.AddHostedService<OrderConsumer>();
var app = builder.Build();
app.MapGrpcService<ReportEndpoint>();
app.Run();

sealed class ReportEndpoint(Warehouse warehouse) : Sales.SalesBase
{
    public override async Task<SummaryResponse> Summary(SummaryRequest request, ServerCallContext context)
    {
        // Group before aggregation so a retried delivery is counted only once,
        // even before ClickHouse merges its data parts.
        const string sql = """
            SELECT countIf(cancelled=0), countIf(cancelled=1), sum(amount)
            FROM (SELECT eventId, any(isCancelled) AS cancelled, any(kurus) AS amount
                  FROM order_events GROUP BY eventId)
            FORMAT TabSeparated
            """;
        var row = (await warehouse.Execute(sql, context.CancellationToken)).Trim().Split('\t');
        return new() { Orders = long.Parse(row[0]), Cancellations = long.Parse(row[1]), NetKurus = long.Parse(row[2]) };
    }
}

sealed class Warehouse(HttpClient http)
{
    public async Task<string> Execute(string query, CancellationToken ct)
    {
        using var response = await http.PostAsync("/", new StringContent(query, Encoding.UTF8, "text/plain"), ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }
}
sealed class OrderConsumer(Warehouse warehouse, IConfiguration cfg, ILogger<OrderConsumer> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Consume(ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Reporting connection interrupted");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    async Task Consume(CancellationToken ct)
    {
        await warehouse.Execute("""
            CREATE TABLE IF NOT EXISTS order_events (
              eventId UUID, orderId UUID, isCancelled UInt8, kurus Int64, created DateTime64(3,'UTC')
            ) ENGINE = ReplacingMergeTree ORDER BY eventId
            """, ct);
        var factory = new ConnectionFactory { Uri = new Uri(cfg.GetConnectionString("Rabbit")!), AutomaticRecoveryEnabled = false };
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        const string queue = "pazarnova.orders";
        await channel.QueueDeclareAsync(queue, true, false, false, cancellationToken: ct);
        await channel.BasicQosAsync(0, 10, false, ct);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, message) =>
        {
            try
            {
                var ev = JsonSerializer.Deserialize<OutboxEvent>(message.Body.Span) ?? throw new JsonException();
                var row = JsonSerializer.Serialize(new { eventId = ev.Id, orderId = ev.OrderId,
                    isCancelled = ev.Cancelled ? 1 : 0, kurus = ev.Amount,
                    created = ev.Created.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) });
                await warehouse.Execute("INSERT INTO order_events FORMAT JSONEachRow\n" + row, ct);
                await channel.BasicAckAsync(message.DeliveryTag, false, ct);
            }
            catch (JsonException)
            {
                log.LogError("Rejected invalid order event {Id}", message.BasicProperties.MessageId);
                await channel.BasicRejectAsync(message.DeliveryTag, false, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Failed to store order event");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                await channel.BasicNackAsync(message.DeliveryTag, false, true, ct);
            }
        };
        await channel.BasicConsumeAsync(queue, false, consumer, ct);
        while (channel.IsOpen && connection.IsOpen) await Task.Delay(2000, ct);
    }
}

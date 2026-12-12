using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RabbitMQ.Client;

namespace PazarNova.Infrastructure;

public sealed class OutboxPublisher(StoreDb db, IConfiguration config)
{
    // At-least-once delivery. Consumers deduplicate by event ID.
    public async Task PublishAsync()
    {
        var batch = await db.Outbox.Where(x => !x.Sent).OrderBy(x => x.Created).Take(100).ToListAsync();
        if (batch.Count == 0) return;
        var factory = new ConnectionFactory { Uri = new Uri(config.GetConnectionString("Rabbit")!) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true));
        const string queue = "pazarnova.orders";
        await channel.QueueDeclareAsync(queue, true, false, false);
        foreach (var ev in batch)
        {
            var props = new BasicProperties { Persistent = true, MessageId = ev.Id.ToString() };
            await channel.BasicPublishAsync("", queue, true, props, JsonSerializer.SerializeToUtf8Bytes(ev));
            ev.Sent = true;
        }
        await db.SaveChangesAsync();
    }
}

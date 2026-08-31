using Dapper;
using Npgsql;
using StackExchange.Redis;
using System.Text.Json;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<TicketWorkerService>();
var host = builder.Build();
host.Run();

public class TicketWorkerService : BackgroundService
{
    private readonly IConfiguration _config;
    private readonly ILogger<TicketWorkerService> _logger;

    public TicketWorkerService(IConfiguration config, ILogger<TicketWorkerService> logger)
    {
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var valkeyConnStr = _config["VALKEY_CONN"] ?? "localhost:6379,password=redis_password";
        var pgConnStr = _config["DB_CONN"] ?? "Host=localhost;Port=9999;Username=postgres;Password=postgres_superuser_pass;Database=movie_ticket_db;Multiplexing=true";
        var natsUrl = _config["NATS_URL"] ?? "nats://localhost:4222";

        var redis = await ConnectionMultiplexer.ConnectAsync(valkeyConnStr);
        var valkeyDb = redis.GetDatabase();
        
        await using var nats = new NatsConnection(new NatsOpts { Url = natsUrl });
        var js = new NatsJSContext(nats);

        var consumer = await js.CreateOrUpdateConsumerAsync("TICKET_EVENTS", new ConsumerConfig 
        {
            Name = "ticket_worker_consumer_dotnet",
            DurableName = "ticket_worker_consumer_dotnet",
            FilterSubject = "ticket.trans_payment.>",
            AckPolicy = ConsumerConfigAckPolicy.Explicit,
            DeliverPolicy = ConsumerConfigDeliverPolicy.All
        }, cancellationToken: stoppingToken);

        _logger.LogInformation("💳 API Worker (C#) is running and listening to payment events...");

        // 👉 เปลี่ยนมารับเป็น <byte[]> (ข้อมูลดิบ) ป้องกัน NATS แปลง String พัง
        await foreach (var msg in consumer.ConsumeAsync<byte[]>(cancellationToken: stoppingToken))
        {
            try
            {
                // แปลง Byte เป็น String ด้วยตัวเอง ชัวร์สุด!
                var rawText = System.Text.Encoding.UTF8.GetString(msg.Data ?? Array.Empty<byte>());
                _logger.LogInformation($"📥 [NATS ได้รับข้อความ] : {rawText}");

                if (string.IsNullOrWhiteSpace(rawText))
                {
                    _logger.LogWarning("⚠️ ข้าม: ข้อความว่างเปล่า");
                    await msg.AckAsync(cancellationToken: stoppingToken);
                    continue;
                }

		using var jsonDoc = JsonDocument.Parse(rawText);
                var payload = jsonDoc.RootElement;
                JsonElement record;

                // 👉 1. ลองหาแบบมี "input" ก่อน
                if (payload.TryGetProperty("input", out var inputElement) && 
                    inputElement.TryGetProperty("record", out var recordElement))
                {
                    record = recordElement;
                }
                // 👉 2. ถ้าหา "input" ไม่เจอ ให้ลองหา "record" ตรงๆ ดื้อๆ เลย
                else if (payload.TryGetProperty("record", out var directRecordElement))
                {
                    record = directRecordElement;
                }
                else
                {
                    _logger.LogWarning("⚠️ ข้าม: หา 'record' ใน JSON ไม่เจอทั้ง 2 รูปแบบ");
                    await msg.AckAsync(cancellationToken: stoppingToken);
                    continue;
                }

                // ดึง status จาก record ตามปกติ
                var paymentStatus = record.TryGetProperty("status", out var statusEl) ? statusEl.GetString() : null;
                if (paymentStatus != "Success")
                {
                    _logger.LogWarning($"⚠️ ข้าม: status ไม่ใช่ Success (เป็น {paymentStatus})");
                    await msg.AckAsync(cancellationToken: stoppingToken);
                    continue;
                }

                var tempIdStr = record.TryGetProperty("trans_temp_id", out var idEl) ? idEl.GetString() : null;
                if (!Guid.TryParse(tempIdStr, out var tempId))
                {
                    _logger.LogWarning($"⚠️ ข้าม: trans_temp_id ไม่ใช่ Guid ({tempIdStr})");
                    await msg.AckAsync(cancellationToken: stoppingToken);
                    continue;
                }

                _logger.LogInformation($"🔍 กำลังค้นหาข้อมูลการจอง ID: {tempId}");

                await using var pgDb = new NpgsqlConnection(pgConnStr);
                await pgDb.OpenAsync(stoppingToken);

                var transTemp = await pgDb.QueryFirstOrDefaultAsync<TransTempDto>(
                    "SELECT id AS Id, showtime_id AS ShowtimeId, seats::text AS SeatsRaw FROM trans_temp WHERE id = @Id",
                    new { Id = tempId });

                if (transTemp == null)
                {
                    _logger.LogWarning($"❌ ไม่พบข้อมูลการจอง trans_temp (ID: {tempId}) ใน DB");
                    await msg.AckAsync(cancellationToken: stoppingToken);
                    continue;
                }

                var cleanStr = transTemp.SeatsRaw?.Trim('{', '}') ?? "";
                var seats = string.IsNullOrEmpty(cleanStr) ? Array.Empty<string>() : cleanStr.Split(',');
                var seatsPgArray = "{" + string.Join(",", seats) + "}";

                await using var tx = await pgDb.BeginTransactionAsync(stoppingToken);
                try
                {
                    await pgDb.ExecuteAsync(@"
                        UPDATE showtime_seats SET status = 'Sold' 
                        WHERE showtime_id = @ShowtimeId AND seat_no = ANY(@Seats::text[])",
                        new { ShowtimeId = transTemp.ShowtimeId, Seats = seatsPgArray }, tx);

                    await pgDb.ExecuteAsync(
                        "UPDATE trans_temp SET status = 'Success' WHERE id = @Id",
                        new { Id = tempId }, tx);

                    await tx.CommitAsync(stoppingToken);
                    _logger.LogInformation($"🎉 ตัดสต็อก DB สำเร็จ! รอบ: {transTemp.ShowtimeId}, ที่นั่ง: {string.Join(",", seats)}");

                    foreach (var seat in seats)
                    {
                        // ปลดล็อก Bouncer และอัปเดต Hash ให้เป็น Sold ทันที
                        await valkeyDb.KeyDeleteAsync($"lock:showtime:{transTemp.ShowtimeId}:seat:{seat}");
                        await valkeyDb.HashSetAsync($"showtime:{transTemp.ShowtimeId}:seats", seat, "Sold");
                    }

                    // ยิง Pub/Sub
                    var notiPayload = new { TransTempId = tempId.ToString(), Status = "Success" };
                    await valkeyDb.PublishAsync("ticket-notifications", JsonSerializer.Serialize(notiPayload));
                    
                    _logger.LogInformation($"🚀 ตะโกนบอก SignalR สำเร็จ (Group: trans_{tempId})");

                    await msg.AckAsync(cancellationToken: stoppingToken);
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync(stoppingToken);
                    _logger.LogError(ex, "❌ ตัดสต็อกพลาด (Rollback DB)");
                }
            }
            catch (JsonException)
            {
                _logger.LogWarning("⚠️ ข้าม: ไม่ใช่รูปแบบ JSON ที่ถูกต้อง");
                await msg.AckAsync(cancellationToken: stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ เกิด Error ร้ายแรงใน Loop");
                await msg.AckAsync(cancellationToken: stoppingToken); 
            }
        }
    }

    private class TransTempDto
    {
        public Guid Id { get; set; } 
        public int ShowtimeId { get; set; }
        public string SeatsRaw { get; set; } = string.Empty;
    }
}
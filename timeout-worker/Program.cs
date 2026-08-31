using Dapper;
using Npgsql;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<TimeoutJobWorker>();
var host = builder.Build();
host.Run();

public class TimeoutJobWorker : BackgroundService
{
    private readonly IConfiguration _config;
    private readonly ILogger<TimeoutJobWorker> _logger;

    public TimeoutJobWorker(IConfiguration config, ILogger<TimeoutJobWorker> logger)
    {
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var valkeyConnStr = _config["VALKEY_CONN"] ?? "localhost:6379,password=redis_password";
        var pgConnStr = _config["DB_CONN"] ?? "Host=localhost;Port=9999;Username=postgres;Password=postgres_superuser_pass;Database=movie_ticket_db;Multiplexing=true";

        var redis = await ConnectionMultiplexer.ConnectAsync(valkeyConnStr);
        var valkeyDb = redis.GetDatabase();

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            // ล็อกการทำงานไว้ 50 วินาที ป้องกันรันซ้อน
            bool lockAcquired = await valkeyDb.StringSetAsync("cron:lock:timeout_job", "locked", TimeSpan.FromSeconds(50), When.NotExists);
            if (!lockAcquired) continue;

            _logger.LogInformation("🧹 [Timeout Worker] กำลังตรวจสอบรายการจองที่หมดอายุ...");

            try
            {
                await using var pgDb = new NpgsqlConnection(pgConnStr);
                await pgDb.OpenAsync(stoppingToken);

                var sql = @"
                    UPDATE trans_temp 
                    SET status = 'Expired' 
                    WHERE status = 'Lock' AND created_at < NOW() - INTERVAL '10 minutes'
                    RETURNING showtime_id AS ShowtimeId, seats::text AS SeatsRaw;";

                var expiredRecords = await pgDb.QueryAsync<ExpiredTempDto>(sql);

                int count = 0;
                foreach (var record in expiredRecords)
                {
                    var cleanStr = record.SeatsRaw?.Trim('{', '}') ?? "";
                    if (string.IsNullOrEmpty(cleanStr)) continue;

                    var seats = cleanStr.Split(',');

                    foreach (var seat in seats)
                    {
                        await valkeyDb.KeyDeleteAsync($"lock:showtime:{record.ShowtimeId}:seat:{seat}");
                        await valkeyDb.HashSetAsync($"showtime:{record.ShowtimeId}:seats", seat, "Available");
                    }
                    count++;
                }

                if (count > 0)
                {
                    _logger.LogInformation($"✅ คืนที่นั่งหมดอายุเข้าสู่ระบบสำเร็จ {count} รายการ");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ เกิดข้อผิดพลาดขณะทำงาน Timeout Job");
            }
        }
    }

    private class ExpiredTempDto
    {
        public int ShowtimeId { get; set; }
        public string SeatsRaw { get; set; } = string.Empty;
    }
}
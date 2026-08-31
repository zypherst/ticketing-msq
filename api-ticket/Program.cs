using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using StackExchange.Redis;
using Dapper;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// อนุญาต CORS ให้ Frontend (Nginx บน localhost) สามารถยิง API และต่อ SignalR ได้
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins("http://192.168.200.146") 
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials(); // จำเป็นมากสำหรับ SignalR
    });
});

var valkeyConnStr = builder.Configuration["VALKEY_CONN"] ?? "localhost:6379,password=redis_password";
var pgConnStr = builder.Configuration["DB_CONN"] ?? "Host=localhost;Port=9999;Username=postgres;Password=postgres_superuser_pass;Database=movie_ticket_db;Multiplexing=true";

builder.Services.AddSingleton<IConnectionMultiplexer>(ConnectionMultiplexer.Connect(valkeyConnStr));
builder.Services.AddScoped<NpgsqlConnection>(_ => new NpgsqlConnection(pgConnStr));

// ลงทะเบียน SignalR และ Background Service สำหรับรอฟัง Valkey Pub/Sub
builder.Services.AddSignalR();
builder.Services.AddHostedService<ValkeySubscriberService>();

var app = builder.Build();

app.UseCors(); // เปิดใช้งาน CORS ก่อน Map Route ต่างๆ

// ==========================================
// SignalR Hub
// ==========================================
app.MapHub<TicketHub>("/ticket-hub");

// ==========================================
// API ดูผังที่นั่ง
// ==========================================
app.MapGet("/api/showtimes/{id}/seats", async (int id, IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var seats = await db.HashGetAllAsync($"showtime:{id}:seats");
    var result = seats.ToDictionary(h => h.Name.ToString(), h => h.Value.ToString());
    return Results.Ok(result);
});

// ==========================================
// API ล็อกที่นั่ง (Bouncer)
// ==========================================
app.MapPost("/api/tickets/lock", async ([FromBody] LockRequest req, IConnectionMultiplexer redis, NpgsqlConnection pgDb, ILogger<WebApplication> logger) =>
{
    var db = redis.GetDatabase();
    var lockedSeats = new List<string>();
    bool allLocked = true;

    foreach (var seat in req.Seats)
    {
        var lockKey = $"lock:showtime:{req.ShowtimeId}:seat:{seat}";
        bool isLocked = await db.StringSetAsync(lockKey, req.UserId, TimeSpan.FromMinutes(10), When.NotExists);
        if (isLocked) lockedSeats.Add(seat);
        else
        {
            allLocked = false;
            break;
        }
    }

    if (!allLocked)
    {
        foreach (var seat in lockedSeats) await db.KeyDeleteAsync($"lock:showtime:{req.ShowtimeId}:seat:{seat}");
        return Results.Conflict(new { message = "ขออภัย ที่นั่งบางส่วนถูกจองไปแล้ว กรุณาเลือกใหม่" });
    }

    string seatsPgArray = "{" + string.Join(",", req.Seats) + "}";
    var sql = @"
        INSERT INTO trans_temp (showtime_id, seats, total_price, status) 
        VALUES (@ShowtimeId, @Seats::text[], @TotalPrice, 'Lock') 
        RETURNING id;";

    try 
    {
        await pgDb.OpenAsync();
        
        // 👉 1. แก้เป็น <Guid> ให้สอดคล้องกับตารางใน Database
        var transTempId = await pgDb.ExecuteScalarAsync<Guid>(sql, new { 
            ShowtimeId = req.ShowtimeId, 
            Seats = seatsPgArray,
            TotalPrice = req.TotalPrice
        });

        var hashEntries = req.Seats.Select(s => new HashEntry(s, "Lock")).ToArray();
        await db.HashSetAsync($"showtime:{req.ShowtimeId}:seats", hashEntries);

        return Results.Ok(new { 
            message = "ล็อกที่นั่งสำเร็จ", 
            trans_temp_id = transTempId, // จะถูกส่งกลับไปในรูปแบบ String (Guid)
            expire_in_minutes = 10
        });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "❌ บันทึกลง Database พลาด!");
        foreach (var seat in req.Seats) await db.KeyDeleteAsync($"lock:showtime:{req.ShowtimeId}:seat:{seat}");
        return Results.Problem(detail: ex.Message, statusCode: 500); 
    }
});

app.Run("http://*:5000");

// ==========================================
// คลาสสำหรับ SignalR 
// ==========================================
public class TicketHub : Hub
{
    // 👉 2. เปลี่ยน parameter เป็น string เพื่อรองรับ UUID
    public async Task JoinTransaction(string transTempId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, $"trans_{transTempId}");
    }
}

// ==========================================
// คลาสสำหรับรับข้อความจาก Valkey และยิง SignalR
// ==========================================
public class ValkeySubscriberService : BackgroundService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly IHubContext<TicketHub> _hubContext;

    public ValkeySubscriberService(IConnectionMultiplexer redis, IHubContext<TicketHub> hubContext)
    {
        _redis = redis;
        _hubContext = hubContext;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var subscriber = _redis.GetSubscriber();
        
        await subscriber.SubscribeAsync("ticket-notifications", async (channel, message) =>
        {
            try
            {
                var payload = JsonSerializer.Deserialize<NotificationPayload>(message.ToString());
                if (payload != null)
                {
                    await _hubContext.Clients.Group($"trans_{payload.TransTempId}")
                                     .SendAsync("ReceiveTicketStatus", payload.Status);
                }
            }
            catch { /* จัดการ Error Logging */ }
        });
    }
}

public class NotificationPayload
{
    // 👉 3. เปลี่ยนจาก int เป็น string เพื่อรับค่า UUID ที่ Publish มาจาก Worker
    public string TransTempId { get; set; } = string.Empty; 
    public string Status { get; set; } = string.Empty;
}

public class LockRequest
{
    public int ShowtimeId { get; set; }
    public string[] Seats { get; set; } = Array.Empty<string>();
    public string UserId { get; set; } = string.Empty;
    public decimal TotalPrice { get; set; } 
}
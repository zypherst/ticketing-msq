using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Dapper;

var builder = WebApplication.CreateBuilder(args);

// ตั้งค่าการเชื่อมต่อ PostgreSQL
var pgConnStr = builder.Configuration["DB_CONN"] ?? "Host=localhost;Port=9999;Username=postgres;Password=postgres_superuser_pass;Database=movie_ticket_db;Multiplexing=true";

builder.Services.AddScoped<NpgsqlConnection>(_ => new NpgsqlConnection(pgConnStr));

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins("http://192.168.200.146") // อนุญาตให้ Frontend ยิงมาได้
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials(); // จำเป็นสำหรับ SignalR
    });
});

var app = builder.Build();

// เพิ่มหลัง app.Build();
app.UseCors();

// ==========================================
// API ชำระเงิน (จำลองการจ่ายสำเร็จ)
// ==========================================
app.MapPost("/api/payments/pay", async ([FromBody] PaymentRequest req, NpgsqlConnection pgDb, ILogger<WebApplication> logger) =>
{
    // ในระบบจริง จะมีการยิง API ไปหาธนาคาร (เช่น Stripe, Omise, GBPrimePay)
    // แต่เพื่อจำลองสถานการณ์ เราจะถือว่าจ่ายเงิน "สำเร็จ" ทันที

    var sql = @"
        INSERT INTO trans_payment (trans_temp_id, amount, payment_method, status) 
        VALUES (@TransTempId, @Amount, @PaymentMethod, 'Success') 
        RETURNING id;";

    try 
    {
        await pgDb.OpenAsync();
        
        // *หมายเหตุ: ถ้าคอลัมน์ id ในตาราง trans_payment ของคุณเป็น UUID ให้เปลี่ยน <int> เป็น <Guid> 
        var paymentId = await pgDb.ExecuteScalarAsync<Guid>(sql, new { 
            TransTempId = req.TransTempId, // ID จากตอนที่จองที่นั่งได้
            Amount = req.Amount,
            PaymentMethod = req.PaymentMethod
        });

        // คืนค่ากลับไปให้หน้าเว็บแสดง Loading... 
        // เพราะกระบวนการออกตั๋วจริง (ตัดสต็อก) กำลังจะถูกรันอยู่เบื้องหลังผ่าน Message Queue
        return Results.Ok(new { 
            message = "ชำระเงินสำเร็จ ระบบกำลังออกตั๋ว...", 
            payment_id = paymentId 
        });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "❌ บันทึกการชำระเงินพลาด!");
        return Results.Problem(detail: ex.Message, statusCode: 500); 
    }
});

// รันที่พอร์ต 5001 จะได้ไม่ชนกับ API Ticket
app.Run("http://*:5001");

// --- Models ---
public class PaymentRequest
{
    // *หมายเหตุ: ถ้า trans_temp_id ของคุณเป็น UUID ให้เปลี่ยน int เป็น Guid
    public Guid TransTempId { get; set; } 
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; } = "CreditCard";
}
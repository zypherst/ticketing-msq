# Movie Ticket Booking System Architecture (High Concurrency)

เอกสารสรุปสถาปัตยกรรมระบบจองตั๋วภาพยนตร์ที่ออกแบบมาเพื่อรองรับผู้ใช้งานหลักหมื่นคนพร้อมกัน (High Concurrency) โดยใช้สถาปัตยกรรมแบบ Event-Driven, CQRS, The Bouncer Pattern และ Real-time WebSocket

## 🏗️ Tech Stack

| Component | Technology | Role |
| :--- | :--- | :--- |
| **Database** | PostgreSQL 16 + Pgpool-II | เก็บข้อมูล Master Data และ Transaction หลัก |
| **Cache & Lock** | Valkey (Redis-compatible) | Bouncer ด่านหน้า (SETNX), Read-Model (CQRS), และ Pub/Sub สำหรับ SignalR |
| **Message Broker** | NATS JetStream | จัดการคิว Event (Pub/Sub) แบบ High Throughput |
| **CDC Tool** | Sequin | ดักจับการเปลี่ยนแปลงระดับ WAL จาก Postgres ส่งเข้า NATS อัตโนมัติ |
| **Backend & Worker**| .NET 8 (C#) & Go 1.22 | ประมวลผล Business Logic ในรูปแบบ Pure Docker Image |
| **Real-time Comms** | SignalR (WebSockets) | ส่งสถานะการจองกลับไปยัง Client แบบ Real-time ทันทีที่ออกตั๋วเสร็จ |

## 🚀 Services in the Ecosystem

1. **`cache-worker` (Go)** 
   - **หน้าที่:** ซิงค์ข้อมูล Master Data และสถานะที่นั่งจาก Database สู่ Valkey แบบ Real-time 
2. **`api-ticket` (.NET 8)** 
   - **หน้าที่:** ดึงผังที่นั่ง, รับ Request จองที่นั่ง (Bouncer Pattern) และเป็น SignalR Hub
   - **กลไกพิเศษ:** ใช้งาน `ValkeySubscriberService` เพื่อรับ Message แจ้งเตือนการจองสำเร็จจาก Worker แล้วส่งต่อให้ Frontend ผ่าน SignalR
3. **`api-payment` (.NET 8)** 
   - **หน้าที่:** จำลองระบบรับชำระเงิน บันทึกข้อมูลลง `trans_payment` เพื่อให้ Sequin สร้าง Event
4. **`api-worker` (.NET 8 Worker Service)** 
   - **หน้าที่:** ตัดสต็อกที่นั่งเมื่อลูกค้าจ่ายเงินสำเร็จ
   - **กลไก:** ฟัง Event การจ่ายเงิน -> อัปเดตตารางจริง -> ปลดล็อก Valkey -> ยิง Publish บอก `api-ticket` ว่าเสร็จแล้ว
5. **`timeout-worker` (.NET 8 Worker Service)** 
   - **หน้าที่:** ตรวจสอบและเคลียร์ที่นั่งที่ถูกล็อกไว้แต่ไม่มีการจ่ายเงินภายใน 10 นาที
   - **กลไก:** ใช้ Distributed Lock (`SETNX`) ป้องกัน Worker แย่งกันทำงาน รันเช็กทุกๆ 1 นาที

## 🔄 Core Data Flow (Full Booking Lifecycle)

1. **Browsing (Read Phase):** 
   - ผู้ใช้เปิดแอป -> `api-ticket` ดึงสถานะที่นั่งจาก Valkey ด้วย `HGETALL` (เร็วระดับเสี้ยววินาที)
2. **Locking (Bouncer Phase):** 
   - ผู้ใช้เลือกที่นั่ง -> `api-ticket` ยิง `SETNX` เข้า Valkey พร้อมระบุ TTL 10 นาที
   - ถ้าสำเร็จ -> Insert ลง `trans_temp` (Postgres) ได้ ID การจองกลับมา
   - Frontend นำ ID การจองไปเชื่อมต่อ **SignalR Hub** เพื่อรอฟังผล
3. **Payment (Event Generation Phase):** 
   - ผู้ใช้จ่ายเงิน -> `api-payment` Insert ลง `trans_payment`
   - Sequin (CDC) ดักจับข้อมูลส่งเข้า NATS Stream
4. **Processing (Resolution Phase):** 
   - `api-worker` รับ Event จาก NATS -> เริ่ม Database Transaction ตัดสต็อกที่นั่ง -> ปลดล็อก Valkey
5. **Real-time Notification (SignalR Phase):**
   - `api-worker` ส่ง Publish เข้า Valkey Channel `ticket-notifications`
   - `api-ticket` ได้รับข้อความ -> ส่ง SignalR ถึง Frontend ของลูกค้ารายนั้นให้แสดงตั๋วทันที
6. **Cache Sync (Auto-Update Phase):** 
   - Sequin จับ Event ที่ตารางที่นั่งถูกแก้ ส่งเข้า NATS -> `cache-worker` ตื่นมาอัปเดตสถานะใน Valkey ให้ผู้ใช้คนอื่นเห็นว่า 'Sold' (จบ Loop)

## ⏳ Edge Case: Auto-Expiration
- หากผ่านไป 10 นาทีแล้วไม่มี Event จ่ายเงิน -> `timeout-worker` จะกวาด `trans_temp` เปลี่ยนเป็น Expired -> ลบ Lock ใน Valkey คืนพื้นที่ให้คนอื่น
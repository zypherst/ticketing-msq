package main

import (
	"context"
	"encoding/json"
	"fmt"
	"log"
	"os"
	"os/signal"
	"syscall"

	"github.com/nats-io/nats.go"
	"github.com/nats-io/nats.go/jetstream"
	"github.com/redis/go-redis/v9"
)

type SequinPayload struct {
	Action   string                 `json:"action"`
	Record   map[string]interface{} `json:"record"`
	Metadata struct {
		TableName   string `json:"table_name"`
		TableSchema string `json:"table_schema"`
	} `json:"metadata"`
}

// ฟังก์ชันช่วยดึง ENV ถ้าไม่มีให้ใช้ Default
func getEnv(key, fallback string) string {
	if value, exists := os.LookupEnv(key); exists {
		return value
	}
	return fallback
}

func main() {
	ctx := context.Background()

	// ดึงค่าการเชื่อมต่อจาก Environment Variables
	valkeyAddr := getEnv("VALKEY_ADDR", "localhost:6379")
	valkeyPass := getEnv("VALKEY_PASS", "redis_password")
	natsUrl := getEnv("NATS_URL", "nats://localhost:4222")

	// 1. เชื่อมต่อ Valkey
	rdb := redis.NewClient(&redis.Options{
		Addr:     valkeyAddr,
		Password: valkeyPass,
	})
	if err := rdb.Ping(ctx).Err(); err != nil {
		log.Fatalf("เชื่อมต่อ Valkey ไม่สำเร็จ: %v", err)
	}
	log.Printf("✅ Connected to Valkey at %s", valkeyAddr)

	// 2. เชื่อมต่อ NATS
	nc, err := nats.Connect(natsUrl)
	if err != nil {
		log.Fatalf("เชื่อมต่อ NATS ไม่สำเร็จ: %v", err)
	}
	defer nc.Close()
	log.Printf("✅ Connected to NATS at %s", natsUrl)

	// ... (โค้ดส่วนที่เหลือเหมือนเดิมทั้งหมด เริ่มจาก js, _ := jetstream.New(nc))
    
	js, _ := jetstream.New(nc)
	cons, _ := js.CreateOrUpdateConsumer(ctx, "MASTER_DATA_EVENTS", jetstream.ConsumerConfig{
		Durable:       "cache_worker_consumer",
		FilterSubject: "master.>",
		AckPolicy:     jetstream.AckExplicitPolicy,
	})

	log.Println("✅ Cache Worker is running and listening to JetStream...")

	cc, _ := cons.Consume(func(msg jetstream.Msg) {
		var payload SequinPayload
		if err := json.Unmarshal(msg.Data(), &payload); err != nil {
			log.Printf("❌ ถอดรหัส JSON พลาด: %v", err)
			msg.Ack()
			return
		}

		// ดึง ID ออกมา
		recordID := fmt.Sprintf("%v", payload.Record["id"])
		// แปลงตัว Record กลับเป็น JSON String เพื่อเซฟลง Valkey
		recordJSON, _ := json.Marshal(payload.Record)
		// ดึงชื่อตารางจาก Metadata (ไม่ต้อง Trim public แล้ว)
		tableName := payload.Metadata.TableName

		// --- อัปเดตข้อมูลลง Valkey ตามชื่อตาราง ---
		switch tableName {
		case "movies":
			key := "movie:" + recordID
			if payload.Action == "delete" {
				rdb.Del(ctx, key)
			} else {
				rdb.Set(ctx, key, recordJSON, 0)
			}
			log.Printf("อัปเดตหนัง: %s", key)

		case "branches":
			key := "branch:" + recordID
			rdb.Set(ctx, key, recordJSON, 0)
			log.Printf("อัปเดตสาขา: %s", key)

		case "theaters":
			key := "theater:" + recordID
			rdb.Set(ctx, key, recordJSON, 0)
			log.Printf("อัปเดตโรงภาพยนตร์: %s", key)

		case "showtimes":
			key := "showtime:" + recordID + ":info"
			rdb.Set(ctx, key, recordJSON, 0)
			log.Printf("อัปเดตรอบฉาย: %s", key)

		case "showtime_seats":
			showtimeID := fmt.Sprintf("%v", payload.Record["showtime_id"])
			seatNo := fmt.Sprintf("%v", payload.Record["seat_no"])
			status := fmt.Sprintf("%v", payload.Record["status"])
			key := "showtime:" + showtimeID + ":seats"
			rdb.HSet(ctx, key, seatNo, status)
			log.Printf("อัปเดตที่นั่ง: %s เก้าอี้ %s -> %s", key, seatNo, status)
		}

		msg.Ack()
	})
	defer cc.Stop()

	quit := make(chan os.Signal, 1)
	signal.Notify(quit, syscall.SIGINT, syscall.SIGTERM)
	<-quit
	log.Println("Shutting down Cache Worker...")
}
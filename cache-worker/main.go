package main

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"log"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	_ "github.com/lib/pq"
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

func getEnv(key, fallback string) string {
	if value, exists := os.LookupEnv(key); exists {
		return value
	}
	return fallback
}

// ฟังก์ชันดึงข้อมูลจาก DB มายัดใส่ Valkey
func runInitialSync(db *sql.DB, rdb *redis.Client) {
	ctx := context.Background()
	startTime := time.Now()
	log.Println("🚀 กำลังเริ่ม Manual Initial Sync...")

	syncMasterData := func(tableName, keyPrefix string) {
		query := fmt.Sprintf("SELECT id, row_to_json(t) FROM %s t", tableName)
		rows, err := db.Query(query)
		if err != nil {
			log.Printf("❌ คิวรี %s พลาด: %v", tableName, err)
			return
		}
		defer rows.Close()

		pipe := rdb.Pipeline()
		count := 0
		for rows.Next() {
			var id, jsonData string
			rows.Scan(&id, &jsonData)
			key := fmt.Sprintf("%s:%s", keyPrefix, id)
			if keyPrefix == "showtime" {
				key += ":info"
			}
			pipe.Set(ctx, key, jsonData, 0)
			count++
		}
		pipe.Exec(ctx)
		log.Printf("✅ ซิงค์ %s สำเร็จ (%d รายการ)", tableName, count)
	}

	syncMasterData("movies", "movie")
	syncMasterData("branches", "branch")
	syncMasterData("theaters", "theater")
	syncMasterData("showtimes", "showtime")

	seatRows, err := db.Query("SELECT showtime_id, seat_no, status FROM showtime_seats")
	if err == nil {
		defer seatRows.Close()
		pipe := rdb.Pipeline()
		seatCount := 0
		for seatRows.Next() {
			var showtimeID, seatNo, status string
			seatRows.Scan(&showtimeID, &seatNo, &status)
			key := fmt.Sprintf("showtime:%s:seats", showtimeID)
			pipe.HSet(ctx, key, seatNo, status)
			seatCount++
			if seatCount%5000 == 0 {
				pipe.Exec(ctx)
			}
		}
		pipe.Exec(ctx)
		log.Printf("✅ ซิงค์ showtime_seats สำเร็จ (%d รายการ)", seatCount)
	}
	log.Printf("🎉 ซิงค์ข้อมูลทั้งหมดเสร็จสิ้น ใช้เวลา: %v", time.Since(startTime))
}

func main() {
	ctx := context.Background()
	valkeyAddr := getEnv("VALKEY_ADDR", "localhost:6379")
	valkeyPass := getEnv("VALKEY_PASS", "redis_password")
	natsUrl := getEnv("NATS_URL", "nats://localhost:4222")
	// ใช้ DB_CONN ชี้ไปที่ Master โดยตรงเพื่อให้ไวที่สุด
	dbConn := getEnv("DB_CONN", "postgres://postgres:postgres_superuser_pass@postgres-master:5432/movie_ticket_db?sslmode=disable")

	rdb := redis.NewClient(&redis.Options{Addr: valkeyAddr, Password: valkeyPass})
	if err := rdb.Ping(ctx).Err(); err != nil {
		log.Fatalf("❌ Valkey connection failed: %v", err)
	}

	db, err := sql.Open("postgres", dbConn)
	if err != nil {
		log.Fatalf("❌ PostgreSQL connection failed: %v", err)
	}
	defer db.Close()

	nc, _ := nats.Connect(natsUrl)
	defer nc.Close()
	js, _ := jetstream.New(nc)

	// เปิด HTTP Server สำหรับรับคำสั่ง Manual Sync แบบเบื้องหลัง
	go func() {
		http.HandleFunc("/sync", func(w http.ResponseWriter, r *http.Request) {
			runInitialSync(db, rdb)
			w.Write([]byte("✅ Initial Sync Completed! Check worker logs for details.\n"))
		})
		log.Println("🛠️ Admin API is listening on port 8080 (Try: GET /sync)")
		http.ListenAndServe(":8080", nil)
	}()

	cons, _ := js.CreateOrUpdateConsumer(ctx, "MASTER_DATA_EVENTS", jetstream.ConsumerConfig{
		Durable:       "cache_worker_consumer",
		FilterSubject: "master.>",
		AckPolicy:     jetstream.AckExplicitPolicy,
		DeliverPolicy: jetstream.DeliverAllPolicy,
	})

	log.Println("🚀 Cache Worker (with Admin API) is running...")

	cc, _ := cons.Consume(func(msg jetstream.Msg) {
		var payload SequinPayload
		json.Unmarshal(msg.Data(), &payload)
		
		recordID := fmt.Sprintf("%v", payload.Record["id"])
		recordJSON, _ := json.Marshal(payload.Record)
		tableName := payload.Metadata.TableName

		switch tableName {
		case "movies":
			key := "movie:" + recordID
			if payload.Action == "delete" { rdb.Del(ctx, key) } else { rdb.Set(ctx, key, recordJSON, 0) }
		case "branches":
			key := "branch:" + recordID
			if payload.Action == "delete" { rdb.Del(ctx, key) } else { rdb.Set(ctx, key, recordJSON, 0) }
		case "theaters":
			key := "theater:" + recordID
			if payload.Action == "delete" { rdb.Del(ctx, key) } else { rdb.Set(ctx, key, recordJSON, 0) }
		case "showtimes":
			key := "showtime:" + recordID + ":info"
			if payload.Action == "delete" { rdb.Del(ctx, key) } else { rdb.Set(ctx, key, recordJSON, 0) }
		case "showtime_seats":
			showtimeID := fmt.Sprintf("%v", payload.Record["showtime_id"])
			seatNo := fmt.Sprintf("%v", payload.Record["seat_no"])
			status := fmt.Sprintf("%v", payload.Record["status"])
			rdb.HSet(ctx, fmt.Sprintf("showtime:%s:seats", showtimeID), seatNo, status)
		}
		msg.Ack()
	})

	defer cc.Stop()
	quit := make(chan os.Signal, 1)
	signal.Notify(quit, syscall.SIGINT, syscall.SIGTERM)
	<-quit
}
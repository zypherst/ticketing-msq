# Stage 1: Build Environment
FROM golang:1.26-alpine AS builder

# ติดตั้ง git เพราะ go mod tidy อาจต้องใช้ในการโหลด Dependency บางตัว
RUN apk add --no-cache git

WORKDIR /app

# ก๊อปปี้ไฟล์โค้ด
COPY main.go .

# แยกคำสั่ง RUN ทีละบรรทัด เพื่อหลีกเลี่ยงปัญหาอักขระเว้นวรรคซ่อนเร้น
# และเพื่อให้ Docker Cache ทีละสเต็ป จะได้รู้ว่าพังที่บรรทัดไหน
RUN go mod init cache-worker
RUN go get github.com/nats-io/nats.go@latest
RUN go get github.com/nats-io/nats.go/jetstream
RUN go get github.com/redis/go-redis/v9
RUN go mod tidy
RUN CGO_ENABLED=0 GOOS=linux go build -o cache-worker main.go

# Stage 2: Runtime Environment
FROM alpine:latest

# ติดตั้ง Timezone และ Certificate
RUN apk --no-cache add ca-certificates tzdata

WORKDIR /app

# ก๊อปปี้ไฟล์ Binary ที่ Build เสร็จแล้วมาจาก Stage 1
COPY --from=builder /app/cache-worker .

# สั่งรันโปรแกรม
CMD ["./cache-worker"]
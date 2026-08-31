# Stage 1: Build Environment
FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS builder
WORKDIR /src

# ก๊อปปี้ไฟล์ .csproj และสั่ง Restore (โหลด Library)
COPY ApiTicket.csproj .
RUN dotnet restore

# ก๊อปปี้โค้ดทั้งหมด (Program.cs) เข้าไปแล้วสั่ง Build เป็นโหมด Release
COPY . .
RUN dotnet publish -c Release -o /app/publish /p:UseAppHost=false

# Stage 2: Runtime Environment (ใช้ image เล็กสำหรับรัน)
FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine
WORKDIR /app

# ตั้งค่า Timezone
RUN apk add --no-cache tzdata

# ก๊อปปี้แอปที่คอมไพล์เสร็จแล้วจาก Stage 1
COPY --from=builder /app/publish .

# กำหนด Port ที่ Kestrel จะใช้รันใน Container
ENV ASPNETCORE_URLS=http://+:5000
EXPOSE 5000

# รันแอปพลิเคชัน
ENTRYPOINT ["dotnet", "ApiTicket.dll"]
# Stage 1: Build React App ด้วย Node.js
FROM node:20-alpine AS builder
WORKDIR /app
COPY package.json ./
RUN npm install
COPY . .
RUN npm run build

# Stage 2: Serve ด้วย Nginx
FROM nginx:alpine
# ก๊อปปี้ไฟล์ที่ Build เสร็จแล้วไปวางใน Nginx
COPY --from=builder /app/dist /usr/share/nginx/html
# ก๊อปปี้ไฟล์ Config ของ Nginx สำหรับ React Router
COPY nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 80
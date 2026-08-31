-- 1. ข้อมูลพื้นฐาน (Master Data)
CREATE TABLE movies (
    id INT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title VARCHAR(255) NOT NULL,
    duration_minutes INT NOT NULL,
    release_date DATE NOT NULL,
    is_active BOOLEAN DEFAULT TRUE
);

CREATE TABLE branches (
    id INT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name VARCHAR(255) NOT NULL
);

CREATE TABLE theaters (
    id INT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id INT NOT NULL REFERENCES branches(id) ON DELETE CASCADE,
    name VARCHAR(100) NOT NULL,
    total_seats INT DEFAULT 100 -- Default A-J, 1-10
);

-- 2. รอบฉายและสถานะที่นั่ง (Showtimes & Seats)
CREATE TABLE showtimes (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    movie_id INT NOT NULL REFERENCES movies(id),
    theater_id INT NOT NULL REFERENCES theaters(id),
    show_time TIMESTAMPTZ NOT NULL,
    price DECIMAL(10, 2) NOT NULL
);

CREATE TABLE showtime_seats (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    showtime_id BIGINT NOT NULL REFERENCES showtimes(id) ON DELETE CASCADE,
    seat_no VARCHAR(5) NOT NULL, -- e.g., 'A1', 'J10'
    status VARCHAR(20) DEFAULT 'Available', -- 'Available', 'Lock', 'Sold'
    UNIQUE(showtime_id, seat_no) -- ป้องกันการสร้างที่นั่งซ้ำในรอบเดียวกัน
);

-- 3. ข้อมูลการทำรายการ (Transaction Data - CDC จะจับตาดูตารางเหล่านี้)
CREATE TABLE trans_temp (
    id UUID DEFAULT gen_random_uuid() PRIMARY KEY,
    showtime_id BIGINT NOT NULL REFERENCES showtimes(id),
    seats TEXT[] NOT NULL, -- เก็บที่นั่งเป็น Array เช่น '{"A1", "A2"}' สูงสุด 5 ที่นั่ง
    total_price DECIMAL(10, 2) NOT NULL,
    status VARCHAR(20) DEFAULT 'Lock', -- 'Lock', 'Expired', 'Success'
    created_at TIMESTAMPTZ DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE trans_payment (
    id UUID DEFAULT gen_random_uuid() PRIMARY KEY,
    trans_temp_id UUID NOT NULL REFERENCES trans_temp(id),
    customer_email VARCHAR(255) NOT NULL,
    customer_phone VARCHAR(20) NOT NULL,
    bank_name VARCHAR(50) NOT NULL, -- e.g., 'KBANK', 'SCB'
    amount DECIMAL(10, 2) NOT NULL,
    payment_status VARCHAR(20) NOT NULL, -- 'Success', 'Failed'
    created_at TIMESTAMPTZ DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE trans_ticket (
    id UUID DEFAULT gen_random_uuid() PRIMARY KEY,
    trans_temp_id UUID NOT NULL REFERENCES trans_temp(id) UNIQUE,
    payment_id UUID NOT NULL REFERENCES trans_payment(id) UNIQUE,
    showtime_id BIGINT NOT NULL REFERENCES showtimes(id),
    seats TEXT[] NOT NULL,
    created_at TIMESTAMPTZ DEFAULT CURRENT_TIMESTAMP
);

-- 4. Indexes สำหรับเพิ่มความเร็วในการ Query (High Concurrency)
CREATE INDEX idx_showtimes_movie ON showtimes(movie_id);
CREATE INDEX idx_showtime_seats_status ON showtime_seats(showtime_id, status);
CREATE INDEX idx_trans_temp_created ON trans_temp(created_at);
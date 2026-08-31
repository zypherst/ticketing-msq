-- 1. ล้างข้อมูลเก่า (หากมี) เพื่อให้รันซ้ำได้
TRUNCATE TABLE showtime_seats, showtimes, theaters, branches, movies RESTART IDENTITY CASCADE;

-- 2. สร้างข้อมูลภาพยนตร์ 10 เรื่อง (จำลองหนังดังและหนังไทย)
INSERT INTO movies (title, duration_minutes, release_date) VALUES
('Dune: Part Two', 166, '2024-02-28'),
('Oppenheimer', 180, '2023-07-20'),
('Deadpool & Wolverine', 127, '2024-07-24'),
('Inside Out 2', 96, '2024-06-12'),
('Avatar: The Way of Water', 192, '2022-12-14'),
('Spider-Man: Across the Spider-Verse', 140, '2023-05-31'),
('John Wick: Chapter 4', 169, '2023-03-22'),
('The Batman', 176, '2022-03-03'),
('Interstellar (Re-release)', 169, '2014-11-06'),
('หลานม่า (How to Make Millions Before Grandma Dies)', 125, '2024-04-04');

-- 3. สร้างข้อมูลสาขา (อ้างอิงสาขาของ SF Cinema)
INSERT INTO branches (name) VALUES 
('SF World Cinema Central World'),
('SFX Cinema Mega Bangna'),
('SF Cinema MBK Center'),
('SFX Cinema Central Rama 9'),
('SF Cinema Terminal 21 Asok'),
('SF Cinema The Mall Lifestore Bangkapi');

-- 4. สุ่มสร้างโรงภาพยนตร์ (3-5 โรง ต่อ 1 สาขา) และกำหนดจำนวนแถว
DO $$
DECLARE
    b record;
    num_theaters int;
    i int;
    num_rows int;
BEGIN
    FOR b IN SELECT id FROM branches LOOP
        -- สุ่มจำนวนโรง 3 ถึง 5 โรง
        num_theaters := floor(random() * 3 + 3); 
        FOR i IN 1..num_theaters LOOP
            -- สุ่มจำนวนแถว 5 ถึง 10 แถว (คอลัมน์ฟิกซ์ที่ 10 ดังนั้นจะเป็น 50 ถึง 100 ที่นั่ง)
            num_rows := floor(random() * 6 + 5); 
            INSERT INTO theaters (branch_id, name, total_seats)
            VALUES (b.id, 'Cinema ' || i, num_rows * 10);
        END LOOP;
    END LOOP;
END $$;

-- 5. สร้างรอบฉาย 1 วัน (กำหนดเป็นวันที่ 2026-08-30)
DO $$
DECLARE
    t record;
    m_id int;
    show_hour int;
    show_time_str text;
    hours int[] := ARRAY[11, 15, 19]; -- ประกาศ Array สำหรับเวลาฉาย
BEGIN
    FOR t IN SELECT id FROM theaters LOOP
        -- ใช้ FOREACH ในการวนลูป Array
        FOREACH show_hour IN ARRAY hours LOOP
            -- สุ่มภาพยนตร์ 1 เรื่อง (id 1-10)
            m_id := floor(random() * 10 + 1); 
            show_time_str := '2026-08-30 ' || LPAD(show_hour::text, 2, '0') || ':00:00+07';
            
            INSERT INTO showtimes (movie_id, theater_id, show_time, price)
            VALUES (m_id, t.id, show_time_str::timestamptz, 250.00);
        END LOOP;
    END LOOP;
END $$;

-- 6. สร้างผังที่นั่งตามจำนวนแถวของโรงภาพยนตร์นั้นๆ (คอลัมน์ 1-10, แถว A-J)
DO $$
DECLARE
    st record;
    r int;
    c int;
    row_letter text;
    letters text[] := ARRAY['A','B','C','D','E','F','G','H','I','J'];
    num_rows int;
BEGIN
    -- ดึงข้อมูลรอบฉายและจำนวนที่นั่งของโรงนั้นมาคำนวณ
    FOR st IN SELECT s.id as showtime_id, t.total_seats FROM showtimes s JOIN theaters t ON s.theater_id = t.id LOOP
        num_rows := st.total_seats / 10; -- หาว่ามีกี่แถว (5 ถึง 10 แถว)
        
        FOR r IN 1..num_rows LOOP
            row_letter := letters[r];
            FOR c IN 1..10 LOOP
                -- สร้างที่นั่ง เช่น A1, A2, B1 ...
                INSERT INTO showtime_seats (showtime_id, seat_no, status)
                VALUES (st.showtime_id, row_letter || c, 'Available');
            END LOOP;
        END LOOP;
    END LOOP;
END $$;
import { BrowserRouter, Routes, Route, useNavigate, useParams, useLocation } from 'react-router-dom';
import { useState, useEffect, useRef } from 'react';
import * as signalR from '@microsoft/signalr';

const API_TICKET = "";
const API_PAYMENT = "";

export default function App() {
  const [logs, setLogs] = useState([]);
  const consoleEndRef = useRef(null);

  // ฟังก์ชันเพิ่ม Log พร้อมประทับเวลา
  const addLog = (message) => {
    const time = new Date().toLocaleTimeString('th-TH');
    setLogs(prev => [...prev, `[${time}] ${message}`]);
  };

  // เลื่อน Scrollbar ของ Console ลงล่างสุดอัตโนมัติเวลามี Log ใหม่
  useEffect(() => {
    consoleEndRef.current?.scrollIntoView({ behavior: "smooth" });
  }, [logs]);

  return (
    <BrowserRouter>
      {/* แบ่งหน้าจอเป็น 2 ส่วน: ซ้าย 70% (เนื้อหา), ขวา 30% (Console) */}
      <div className="d-flex" style={{ height: '100vh', overflow: 'hidden' }}>
        
        {/* ========================================== */}
        {/* ฝั่งเนื้อหาหลัก (70%) */}
        {/* ========================================== */}
        <div className="p-4" style={{ width: '70%', overflowY: 'auto' }}>
          <h1 className="text-warning text-center mb-5" style={{ cursor: 'pointer' }} onClick={() => window.location.href='/'}>
            🍿 SF MOVIE TICKET
          </h1>
          <Routes>
            <Route path="/" element={<MovieList addLog={addLog} />} />
            <Route path="/movie/:id" element={<Showtimes addLog={addLog} />} />
            <Route path="/showtime/:id/seats" element={<SeatSelection addLog={addLog} />} />
            <Route path="/payment/:transId" element={<Payment addLog={addLog} />} />
            <Route path="/ticket/:transId" element={<TicketSuccess addLog={addLog} />} />
          </Routes>
        </div>

        {/* ========================================== */}
        {/* ฝั่ง Console (30%) */}
        {/* ========================================== */}
        <div className="bg-black border-start border-secondary p-3" 
             style={{ width: '30%', overflowY: 'auto', fontFamily: 'monospace', fontSize: '13px', color: '#0f0' }}>
          <h5 className="text-light mb-3 border-bottom border-secondary pb-2">🖥️ System Console</h5>
          {logs.length === 0 && <div className="text-muted">Waiting for events...</div>}
          {logs.map((log, i) => (
            <div key={i} className="mb-1">{log}</div>
          ))}
          <div ref={consoleEndRef} />
        </div>

      </div>
    </BrowserRouter>
  );
}

// ==========================================
// 1. หน้าแสดงลิสภาพยนตร์
// ==========================================
function MovieList({ addLog }) {
  const navigate = useNavigate();
  const movies = [
    { id: 1, title: "Dune: Part Two", img: "https://via.placeholder.com/150x220?text=Dune+2" },
    { id: 2, title: "Kung Fu Panda 4", img: "https://via.placeholder.com/150x220?text=Panda+4" }
  ];

  useEffect(() => { addLog("INIT: โหลดหน้าแสดงลิสภาพยนตร์"); }, []);

  return (
    <div>
      <h3 className="mb-4">ภาพยนตร์ที่เข้าฉาย</h3>
      <div className="row">
        {movies.map(m => (
          <div key={m.id} className="col-md-4 mb-3">
            <div className="card bg-secondary text-light h-100" style={{ cursor: 'pointer' }} 
                 onClick={() => { addLog(`USER: เลือกภาพยนตร์ ID: ${m.id}`); navigate(`/movie/${m.id}`); }}>
              <img src={m.img} className="card-img-top" alt={m.title} />
              <div className="card-body text-center">
                <h5 className="card-title">{m.title}</h5>
              </div>
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}

// ==========================================
// 2. หน้าเลือกรอบฉาย
// ==========================================
function Showtimes({ addLog }) {
  const navigate = useNavigate();
  const { id } = useParams();
  
  useEffect(() => { addLog(`INIT: โหลดหน้ารอบฉายของภาพยนตร์ ID: ${id}`); }, [id]);

  const branches = [
    { name: "SF Cinema Central World", times: [{ time: "10:30", showtimeId: 1 }, { time: "13:00", showtimeId: 2 }] },
    { name: "SFX Cinema Rama 9", times: [{ time: "11:00", showtimeId: 4 }, { time: "14:15", showtimeId: 5 }] }
  ];

  return (
    <div>
      <h3 className="mb-4">เลือกรอบฉาย</h3>
      {branches.map((b, idx) => (
        <div key={idx} className="card bg-secondary text-light mb-4">
          <div className="card-header bg-dark text-warning">{b.name}</div>
          <div className="card-body">
            {b.times.map(t => (
              <button key={t.showtimeId} className="btn btn-outline-light me-2 mb-2" 
                      onClick={() => {
                        addLog(`USER: เลือกรอบฉายเวลา ${t.time} (ShowtimeID: ${t.showtimeId})`);
                        navigate(`/showtime/${t.showtimeId}/seats`);
                      }}>
                {t.time}
              </button>
            ))}
          </div>
        </div>
      ))}
    </div>
  );
}

// ==========================================
// 3. หน้าเลือกที่นั่ง
// ==========================================
function SeatSelection({ addLog }) {
  const navigate = useNavigate();
  const { id } = useParams();
  const [seats, setSeats] = useState({});
  const [selected, setSelected] = useState([]);
  
  const rows = ['J', 'I', 'H', 'G', 'F', 'E', 'D', 'C', 'B', 'A'];
  const cols = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

  useEffect(() => {
    addLog(`API: กำลังดึงข้อมูลผังที่นั่งของรอบฉาย ID: ${id}...`);
    fetch(`${API_TICKET}/api/showtimes/${id}/seats`)
      .then(res => res.json())
      .then(data => {
        setSeats(data);
        addLog(`API: ดึงข้อมูลผังที่นั่งสำเร็จ (พบ ${Object.keys(data).length} ที่นั่งถูกจอง/ล็อก)`);
      });
  }, [id]);

  const toggleSeat = (seatId) => {
    if (seats[seatId] === 'Lock' || seats[seatId] === 'Sold') {
      addLog(`WARN: ที่นั่ง ${seatId} ไม่สามารถเลือกได้ (${seats[seatId]})`);
      return;
    }
    if (selected.includes(seatId)) {
      setSelected(selected.filter(s => s !== seatId));
      addLog(`USER: ยกเลิกการเลือกที่นั่ง ${seatId}`);
    } else {
      setSelected([...selected, seatId]);
      addLog(`USER: เลือกที่นั่ง ${seatId}`);
    }
  };

  const handleLockSeats = async () => {
    if (selected.length === 0) return alert("กรุณาเลือกที่นั่ง");
    
    addLog(`API: ส่งคำสั่ง Lock ที่นั่ง: ${selected.join(', ')} ...`);
    
    const req = { showtimeId: parseInt(id), seats: selected, userId: "react_user", totalPrice: selected.length * 200 };
    const res = await fetch(`${API_TICKET}/api/tickets/lock`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(req)
    });
    const data = await res.json();

    if (res.ok) {
      addLog(`SUCCESS: ล็อกที่นั่งสำเร็จ! (TransID: ${data.trans_temp_id})`);
      navigate(`/payment/${data.trans_temp_id}`, { state: { amount: selected.length * 200, seats: selected } });
    } else {
      addLog(`ERROR: บล็อกที่นั่งล้มเหลว (เกิดการจองชนกัน)`);
      alert(data.message || "มีคนจองตัดหน้าไปแล้ว กรุณาเลือกใหม่");
      window.location.reload();
    }
  };

  return (
    <div className="text-center">
      <h3 className="mb-4">ผังโรงภาพยนตร์</h3>
      <div className="bg-light text-dark py-2 mb-4 rounded">SCREEN</div>
      
      <div className="d-inline-block">
        {rows.map(row => (
          <div key={row} className="d-flex justify-content-center mb-2 align-items-center">
            <div className="me-3 fw-bold" style={{width: '20px'}}>{row}</div>
            {cols.map(col => {
              const seatId = `${row}${col}`;
              const status = seats[seatId] || "Available";
              const isSelected = selected.includes(seatId);
              
              let btnClass = "btn-success";
              if (status === "Lock") btnClass = "btn-secondary";
              if (status === "Sold") btnClass = "btn-danger";
              if (isSelected) btnClass = "btn-warning";

              return (
                <button key={seatId} className={`btn ${btnClass} me-1`} 
                        style={{ width: '45px', height: '45px', padding: '0' }}
                        disabled={status !== "Available"}
                        onClick={() => toggleSeat(seatId)}>
                  {col}
                </button>
              );
            })}
            <div className="ms-3 fw-bold" style={{width: '20px'}}>{row}</div>
          </div>
        ))}
      </div>

      <div className="card bg-secondary mt-4 p-3 mx-auto" style={{maxWidth: '500px'}}>
        <h5>ที่นั่งที่เลือก: {selected.join(', ') || '-'}</h5>
        <button className="btn btn-warning w-100 fw-bold mt-2" onClick={handleLockSeats}>ย้ายไปชำระเงิน</button>
      </div>
    </div>
  );
}

// ==========================================
// 4. หน้าชำระเงิน
// ==========================================
function Payment({ addLog }) {
  const { transId } = useParams();
  const navigate = useNavigate();
  const location = useLocation();
  const amount = location.state?.amount || 0;
  const seats = location.state?.seats || [];
  
  const [method, setMethod] = useState("CreditCard");
  const [isPaying, setIsPaying] = useState(false);

  useEffect(() => {
    addLog(`INIT: โหลดหน้าชำระเงิน (TransID: ${transId})`);
    addLog(`SIGNALR: กำลังสร้างการเชื่อมต่อ WebSockets...`);
    
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${API_TICKET}/ticket-hub`)
      .build();

    connection.on("ReceiveTicketStatus", (status) => {
      addLog(`📡 SIGNALR EVENT: ได้รับข้อความอัปเดตสถานะเป็น -> [${status}]`);
      if (status === "Success") {
        addLog(`SUCCESS: ออกตั๋วสมบูรณ์ กำลังเปลี่ยนหน้า...`);
        navigate(`/ticket/${transId}`, { state: { seats, amount, method } });
      }
    });

    connection.start().then(() => {
      addLog(`SIGNALR: เชื่อมต่อสำเร็จ!`);
      addLog(`SIGNALR: เข้าร่วม Group ห้อง [trans_${transId}] เพื่อรอฟังผลการตัดสต็อก`);
      connection.invoke("JoinTransaction", transId);
    }).catch(err => addLog(`ERROR: เชื่อมต่อ SignalR ไม่สำเร็จ: ${err}`));

    return () => {
      addLog(`SIGNALR: ตัดการเชื่อมต่อจาก Group`);
      connection.stop();
    };
  }, [transId, navigate]);

  const handlePay = async () => {
    setIsPaying(true);
    addLog(`USER: กดยืนยันการชำระเงินผ่าน ${method}`);
    addLog(`API: กำลังส่งคำสั่งตัดเงินไปที่ Payment Service...`);
    
    try {
      const res = await fetch(`${API_PAYMENT}/api/payments/pay`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ transTempId: transId, amount: amount, paymentMethod: method })
      });
      const data = await res.json();
      addLog(`API: Payment Response -> ${data.message}`);
      addLog(`SYSTEM: รอ Event ตัดสต็อกจาก Worker ผ่าน NATS -> Valkey -> SignalR...`);
    } catch (e) {
      addLog(`ERROR: เกิดข้อผิดพลาดในการเรียก API Payment`);
      setIsPaying(false);
    }
  };

  return (
    <div className="card bg-secondary text-light p-4 mx-auto mt-5" style={{maxWidth: '500px'}}>
      <h3 className="text-center mb-4">ชำระเงิน</h3>
      <div className="mb-3">
        <h5>ยอดชำระ: <span className="text-warning">{amount} บาท</span></h5>
        <p>ที่นั่ง: {seats.join(', ')}</p>
      </div>
      
      <div className="mb-4">
        <label className="form-label fw-bold">เลือกช่องทางการชำระเงิน</label>
        <select className="form-select" value={method} onChange={e => {
          setMethod(e.target.value);
          addLog(`USER: เปลี่ยนวิธีชำระเงินเป็น ${e.target.value}`);
        }} disabled={isPaying}>
          <option value="CreditCard">💳 บัตรเครดิต / เดบิต</option>
          <option value="Cashcard">🎟️ บัตร Cashcard (SF+)</option>
        </select>
      </div>

      {isPaying ? (
        <div className="alert alert-info text-center">
          <div className="spinner-border spinner-border-sm me-2"></div>
          กำลังประมวลผลการชำระเงิน กรุณารอสักครู่...
        </div>
      ) : (
        <button className="btn btn-success w-100 fw-bold fs-5" onClick={handlePay}>ชำระเงิน {amount} บาท</button>
      )}
    </div>
  );
}

// ==========================================
// 5. หน้าแสดงตั๋ว
// ==========================================
function TicketSuccess({ addLog }) {
  const { transId } = useParams();
  const location = useLocation();
  
  useEffect(() => { addLog(`INIT: แสดงหน้า E-Ticket สมบูรณ์`); }, []);
  
  return (
    <div className="card bg-light text-dark p-4 mx-auto mt-5 text-center" style={{maxWidth: '400px', borderTop: '10px solid #198754'}}>
      <h2 className="text-success mb-3">🎉 ออกตั๋วสำเร็จ!</h2>
      <hr/>
      <h4 className="mb-3">Dune: Part Two</h4>
      <p className="mb-1"><strong>โรงภาพยนตร์:</strong> 4</p>
      
      <div className="bg-dark text-light p-3 rounded my-3">
        <h5>ที่นั่ง: <span className="text-warning">{location.state?.seats?.join(', ')}</span></h5>
      </div>
      
      <p className="text-muted small mb-0">รหัสอ้างอิง: {transId}</p>
      <button className="btn btn-outline-dark mt-4" onClick={() => window.location.href='/'}>กลับหน้าหลัก</button>
    </div>
  );
}
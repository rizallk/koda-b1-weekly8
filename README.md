# KodaWallet — E-Wallet Application (.NET Best Practices)

**KodaWallet (Weekly 8)** berfokus pada penerapan **.NET Best Practices**, meliputi Clean Architecture, Database & Transaction Reliability, Result Pattern, Observability, Idempotency & Resilience, Redis Caching Strategy, serta Automated Testing (Unit & Integration Testing).

---

## 1. Arsitektur & Tech Stack

### Backend (`Ewallet.*`)
* **Framework:** .NET 8 / ASP.NET Core Web API
* **Architecture:** Clean Architecture (`Domain`, `Application`, `Infrastructure`, `Api`)
* **Database & ORM:** Entity Framework Core (SQL Server)
* **Authentication & Authorization:** ASP.NET Core Identity, JWT Bearer Authentication, Policy & Role-Based Access Control (`Admin`, `Customer`)
* **Caching:** Redis
* **Observability:** Structured Logging (`ILogger`), Correlation ID Middleware, Health Checks
* **Testing:** xUnit, Moq, `WebApplicationFactory`

### Frontend (`frontend/`)
* **Framework:** React + Vite
* **State & API Integration:** Fetch dengan Interceptor (JWT & Correlation ID), Auth Context, Protected Routes

---

## 2. Prasyarat & Instalasi Dependency

Pastikan perangkat Anda telah terpasang:
* [.NET SDK 8.0+](https://dotnet.microsoft.com/download)
* [Node.js 20 LTS+](https://nodejs.org/) & npm/yarn
* Database Server (PostgreSQL / SQL Server sesuai provider)
* [Redis Server](https://redis.io/docs/getting-started/) (atau Docker)

### Instalasi Dependency Backend
```bash
cd backend
dotnet restore
```

### Instalasi Dependency Frontend
```bash
cd frontend
npm install
```

---

## 3. Konfigurasi Environment

> **Catatan Keamanan:** Jangan pernah melakukan *commit* file `.env`, `appsettings.Development.json` yang berisi kredensial asli, atau *secret key* ke repository GitHub.

### Backend (`backend/Ewallet.Api/appsettings.json` atau User Secrets)
Salin konfigurasi berikut ke `appsettings.Development.json` atau gunakan `dotnet user-secrets`:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=kodawallet_db;Username=postgres;Password=YOUR_DB_PASSWORD",
    "Redis": "localhost:6379,abortConnect=false"
  },
  "JwtSettings": {
    "SecretKey": "YOUR_SUPER_SECRET_KEY_MINIMUM_32_CHARACTERS",
    "Issuer": "KodaWallet.Api",
    "Audience": "KodaWallet.Client",
    "ExpiryMinutes": 60
  },
  "Caching": {
    "Enabled": true,
    "DefaultTtlMinutes": 5
  }
}
```

### Frontend (`frontend/.env`)
Buat file `.env` berdasarkan `.env.example`:
```env
VITE_API_BASE_URL=https://localhost:7001/api/v1
```

---

## 4. Konfigurasi Redis, Migration & Seeding

### Menjalankan Redis (via Docker)
```bash
docker run -d --name kodawallet-redis -p 6379:6379 redis:7-alpine
```
Pastikan Redis berjalan dengan mengecek:
```bash
docker exec -it kodawallet-redis redis-cli ping
# Output yang diharapkan: PONG
```

### Database Migration (EF Core)
Jalankan perintah berikut dari direktori `backend/` untuk menerapkan skema database terbaru (termasuk tabel `IdempotencyRequests`, `WalletMutations`, dan konfigurasi Concurrency Token / `RowVersion`):
```bash
dotnet ef database update --project Ewallet.Infrastructure --startup-project Ewallet.Api
```

### Data Seeding
Aplikasi dikonfigurasi untuk menjalankan **Database Seeder otomatis** saat startup pada mode `Development` (mengisi data Roles `Admin` & `Customer`, akun default, dan master `PaymentMethods`).

---

## 5. Cara Menjalankan Aplikasi

### Menjalankan Backend Web API
```bash
cd backend/Ewallet.Api
dotnet run
```
* Swagger UI tersedia di: `https://localhost:5041/swagger`
* Health Check Endpoint tersedia di: `https://localhost:5041/health`

### Menjalankan Frontend React
```bash
cd frontend
npm run dev
```
* Aplikasi dapat diakses melalui browser di: `http://localhost:5173`

---

## 6. Menjalankan Automated Testing & Hasil Pengujian

Solusi ini memiliki dua project pengujian terpisah:
1. `Ewallet.UnitTests`: Menguji Domain invariants (`WalletTests`) dan Application business logic (`WalletServiceTests`) secara terisolasi menggunakan **xUnit** dan **Moq**.
2. `Ewallet.IntegrationTests`: Menguji alur *end-to-end* HTTP request, middleware (`CorrelationIdMiddleware`, Global Exception Handler), Authentication/Authorization JWT, serta integrasi database menggunakan **`WebApplicationFactory`**.

### Perintah Menjalankan Test
Jalankan seluruh automated test dari root solution backend:
```bash
cd backend
dotnet test --verbosity normal
```

### Ringkasan Hasil Pengujian Automated Testing
| Test Suite | Cakupan Pengujian | Status |
| :--- | :--- | :---: |
| **`Ewallet.UnitTests.Domain.WalletTests`** | Validasi konstruktor `Wallet`, pencegahan saldo negatif, validasi nominal `IncreaseBalance` & `DecreaseBalance`, serta *edge case* pengurasan saldo hingga `0`. | **PASS** |
| **`Ewallet.UnitTests.Application.WalletServiceTests`** | Mekanisme Idempotency (`RequestTopUpAsync` mengembalikan response tersimpan tanpa duplikasi transaksi), alur `ConfirmTopUpAsync` (penambahan saldo, pencatatan `WalletMutation`, commit UoW), serta simulasi *Optimistic Concurrency Conflict* (rollback transaksi & clear change tracker). | **PASS** |
| **`Ewallet.IntegrationTests.Endpoints.WalletEndpointTests`** | Integrasi endpoint `/api/v1/wallets/me`, propagasi header `X-Correlation-Id`, response `404 ProblemDetails`, penolakan request tanpa token (`401`), signature token palsu (`401`), pembatasan role `Admin` (`403`), serta isolasi data antar-customer. | **PASS** |

---

## 7. Analisis Permasalahan, Solusi & Design Pattern

Berikut adalah hasil evaluasi dari source code Weekly 7 beserta perbaikan yang diterapkan pada Weekly 8:

### A. Database & Transaction Reliability
* **Permasalahan:** Perubahan saldo pada `Wallet`, pembuatan `Transaction`, pembaruan status `TopUpRequest`, dan pencatatan `WalletMutation` berisiko mengalami inkonsistensi apabila terjadi kegagalan di tengah proses atau *race condition* akibat *concurrent request*.
* **Solusi & Pattern:**
  * Menerapkan **Unit of Work (`IUnitOfWork`)** dan **Explicit Database Transaction** (`BeginTransactionAsync`, `CommitTransactionAsync`, `RollbackTransactionAsync`).
  * Menerapkan **Optimistic Concurrency Control** (`RowVersion` / `ConcurrencyCheck`). Ketika terjadi `ConcurrencyConflictException`, sistem otomatis melakukan `RollbackTransactionAsync()`, membersihkan *EF Change Tracker* (`ClearChangeTracker()`), dan mengembalikan status `409 Conflict`.
  * Enkapsulasi aturan bisnis perubahan saldo langsung di dalam Domain Entity (`Wallet.IncreaseBalance()` dan `Wallet.DecreaseBalance()`).

### B. Idempotency & Application Resilience
* **Permasalahan:** Pengiriman ulang request akibat gangguan jaringan (*network retry*) atau klik ganda pada endpoint transaksi (seperti Top-Up dan Transfer) berpotensi menyebabkan transaksi dan penambahan saldo ganda.
* **Solusi & Pattern:**
  * Menerapkan **Idempotency Pattern** menggunakan header `Idempotency-Key` yang disimpan dalam entitas `IdempotencyRequest` beserta hash SHA-256 dari payload request.
  * Jika request dengan key dan payload yang sama dikirim ulang setelah sukses, sistem langsung mengembalikan hasil yang sudah tersimpan tanpa memulai transaksi database baru. Jika key sama namun payload berbeda, sistem menolak dengan error validasi/konflik.
  * Menerapkan **Resilience Pattern** (Timeout & Retry Policy) untuk komunikasi dengan layanan eksternal/database transient error.

### C. Error Handling & Result Pattern
* **Permasalahan:** Penggunaan `try-catch` yang tidak seragam dan pelemparan *exception* untuk alur validasi/bisnis biasa membuat kontrol alur sulit diprediksi dan berisiko membocorkan *stack trace* internal ke client.
* **Solusi & Pattern:**
  * Menerapkan **Result Pattern (`Result<T>`)** pada Application Layer untuk memisahkan kegagalan bisnis/validasi yang terprediksi dari *unexpected system exception*.
  * Menerapkan **Global Exception Handling Middleware** dengan standar format **RFC 7807 (`ProblemDetails`)** yang menyertakan `traceId` dan `correlationId` tanpa menampilkan detail sensitif aplikasi.

### D. Observability & Monitoring
* **Permasalahan:** Sulit melacak alur satu request secara menyeluruh di log ketika terjadi error pada transaksi kompleks.
* **Solusi:**
  * Menambahkan **`CorrelationIdMiddleware`** yang membaca atau menghasilkan header `X-Correlation-Id` pada setiap request/response dan menyisipkannya ke dalam `ILogger` scope.
  * Memisahkan **Structured Application Log** (dengan level `Information`, `Warning`, `Error`) dan **Audit Log** (`WalletMutation`) untuk kebutuhan rekonsiliasi keuangan.
  * Menambahkan endpoint `/health` untuk memantau status kesehatan Web API, Database, dan Redis.

### E. Frontend Refactoring & Integration
* **Permasalahan:** Duplikasi pemanggilan API, penanganan token kedaluwarsa (*session expiration*) yang belum terpusat, serta minimnya *feedback* saat proses transaksi berlangsung.
* **Solusi:**
  * Memusatkan konfigurasi HTTP client menggunakan interceptor untuk menyisipkan JWT token, `X-Correlation-Id`, dan menangani respons `401 Unauthorized` secara otomatis.
  * Memperbaiki manajemen state *loading*, *empty state*, *error boundary*, serta pemisahan *Protected Route* berdasarkan role pengguna.

---

## 8. Strategi Caching & Evaluasi Performa Redis

### Identifikasi Data & Pattern yang Digunakan
1. **Cache-Aside (Lazy Loading) Pattern:**
   * **Data:** Informasi saldo & profil wallet (`wallet:user:{userId}`), daftar metode pembayaran aktif (`payment-methods:active`), dan profil pengguna (`user:profile:{userId}`).
   * **Alasan:** Data ini memiliki rasio pembacaan (*read*) yang jauh lebih tinggi dibandingkan penulisan (*write*).
2. **Cache Invalidation (Write-Through / Explicit Eviction):**
   * Setiap kali terjadi mutasi saldo yang berhasil di-commit ke database (Top-Up Confirmed, Transfer Success), cache key `wallet:user:{userId}` langsung dihapus (*invalidated*) agar pembacaan berikutnya mengambil saldo terbaru yang akurat dari database.
3. **Konfigurasi TTL (Time-To-Live):**
   * Data Master (`payment-methods:active`): TTL **30 menit** (jarang berubah).
   * Data Saldo Wallet (`wallet:user:{userId}`): TTL **2 menit** + *explicit invalidation* saat transaksi terjadi.

### Graceful Degradation (Fallback saat Redis Down)
* Konfigurasi koneksi Redis menggunakan `abortConnect=false` dan dibungkus dalam service abstraction (`ICacheService`) dengan penanganan exception (`RedisConnectionException` / `TimeoutException`).
* Apabila server Redis tidak dapat diakses atau mengalami *timeout*, aplikasi **tidak gagal (no downtime)** melainkan mencatat log `Warning` dan langsung melakukan *fallback* membaca data dari Database utama.

### Evaluasi Performa (Sebelum vs Sesudah Redis)
Pengujian dilakukan pada endpoint dengan frekuensi akses tinggi (`GET /api/v1/wallets/me` dan `GET /api/v1/payment-methods`) menggunakan simulasi beban 100 concurrent requests:

| Metrik Pengujian | Sebelum Redis (Direct DB) | Sesudah Redis (Cache Hit) | Peningkatan / Dampak |
| :--- | :---: | :---: | :--- |
| **Rata-rata Response Time (`GET /wallets/me`)** |  | |  |
| **Rata-rata Response Time (`GET /payment-methods`)** | | | |
| **Beban Query Database (Read Queries)** | | | |
| **Konsistensi Data Pasca-Transaksi** | | | |
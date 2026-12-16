using Microsoft.Data.Sqlite;
using RepairApi.Models;

namespace RepairApi.Database;

/// <summary>
/// Manages SQLite database schema creation, initial seeding, and all parameterized queries.
/// </summary>
public class DatabaseService
{
    private readonly string _connectionString;
    public string DatabasePath { get; }

    // "sqlite" by default; the Firestore subclass reports "firestore"
    public virtual string Provider => "sqlite";

    public static readonly string[] AllowedDeviceTypes = ["Mobile", "Laptop", "Tablet", "Other"];
    public static readonly string[] AllowedStatuses = ["Pending", "In Progress", "Completed"];
    public static readonly string[] AllowedUrgencies = ["Standard", "Express"];

    public DatabaseService(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true
        }.ToString();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    /// <summary>
    /// Creates tables if they do not exist and seeds Indian INR pricing catalog + starter requests.
    /// </summary>
    public virtual void Initialize(bool seedDemoRequests)
    {
        using var conn = OpenConnection();

        using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;";
            pragmaCmd.ExecuteNonQuery();
        }

        using (var schemaCmd = conn.CreateCommand())
        {
            schemaCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS device_profiles (
                    device_type TEXT PRIMARY KEY,
                    label TEXT NOT NULL,
                    avg_replace_cost INTEGER NOT NULL,
                    co2_saved_kg INTEGER NOT NULL,
                    e_waste_kg REAL NOT NULL
                );

                CREATE TABLE IF NOT EXISTS repair_issues (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    device_type TEXT NOT NULL,
                    issue_key TEXT NOT NULL,
                    issue_label TEXT NOT NULL,
                    min_cost INTEGER NOT NULL,
                    max_cost INTEGER NOT NULL,
                    turnaround_hours TEXT NOT NULL,
                    UNIQUE (device_type, issue_key),
                    FOREIGN KEY (device_type) REFERENCES device_profiles (device_type) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS repair_requests (
                    id TEXT PRIMARY KEY,
                    customer_name TEXT NOT NULL,
                    customer_email TEXT NOT NULL,
                    device_type TEXT NOT NULL,
                    device_model TEXT NOT NULL,
                    issue_key TEXT NOT NULL,
                    issue_label TEXT NOT NULL,
                    description TEXT NOT NULL,
                    urgency TEXT NOT NULL DEFAULT 'Standard',
                    est_min INTEGER NOT NULL,
                    est_max INTEGER NOT NULL,
                    replace_cost INTEGER NOT NULL,
                    co2_saved_kg INTEGER NOT NULL,
                    e_waste_kg REAL NOT NULL,
                    status TEXT NOT NULL DEFAULT 'Pending',
                    submitted_at TEXT NOT NULL,
                    ai_diagnosis TEXT NULL,
                    FOREIGN KEY (device_type) REFERENCES device_profiles (device_type)
                );

                CREATE INDEX IF NOT EXISTS idx_requests_status ON repair_requests (status);
                CREATE INDEX IF NOT EXISTS idx_requests_device ON repair_requests (device_type);
                CREATE INDEX IF NOT EXISTS idx_requests_submitted ON repair_requests (submitted_at DESC);
                """;
            schemaCmd.ExecuteNonQuery();
        }

        EnsureColumnExists(conn, "repair_requests", "ai_diagnosis", "TEXT NULL");
        EnsureColumnExists(conn, "repair_requests", "technician_id", "TEXT NULL");
        EnsureColumnExists(conn, "repair_requests", "technician_name", "TEXT NULL");
        EnsureColumnExists(conn, "repair_requests", "tech_auto_assigned", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "repair_requests", "tech_seen", "INTEGER NOT NULL DEFAULT 0");

        using (var techSchemaCmd = conn.CreateCommand())
        {
            techSchemaCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS technicians (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    phone TEXT NOT NULL UNIQUE,
                    email TEXT NULL,
                    service TEXT NOT NULL,
                    area TEXT NOT NULL,
                    address TEXT NULL,
                    details TEXT NULL,
                    pw_salt TEXT NOT NULL,
                    pw_hash TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_requests_technician ON repair_requests (technician_id);
                """;
            techSchemaCmd.ExecuteNonQuery();
        }

        // Customer accounts: a login is required to submit a repair request
        using (var custSchemaCmd = conn.CreateCommand())
        {
            custSchemaCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS customers (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    phone TEXT NOT NULL UNIQUE,
                    email TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    address TEXT NOT NULL,
                    city TEXT NOT NULL,
                    pincode TEXT NOT NULL,
                    pw_salt TEXT NOT NULL,
                    pw_hash TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                """;
            custSchemaCmd.ExecuteNonQuery();
        }

        EnsureColumnExists(conn, "repair_requests", "customer_id", "TEXT NULL");
        EnsureColumnExists(conn, "repair_requests", "customer_phone", "TEXT NULL");
        EnsureColumnExists(conn, "repair_requests", "customer_address", "TEXT NULL");

        using (var custIndexCmd = conn.CreateCommand())
        {
            custIndexCmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_requests_customer ON repair_requests (customer_id);";
            custIndexCmd.ExecuteNonQuery();
        }

        SeedCatalogIfEmpty(conn);
        if (seedDemoRequests) SeedRequestsIfEmpty(conn);
    }

    private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string columnDef)
    {
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = checkCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        reader.Close();

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDef};";
        alterCmd.ExecuteNonQuery();
    }

    private static void SeedCatalogIfEmpty(SqliteConnection conn)
    {
        using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM device_profiles;";
        var count = Convert.ToInt64(countCmd.ExecuteScalar());
        if (count > 0) return;

        using var tx = conn.BeginTransaction();

        var profiles = new[]
        {
            ("Mobile", "Mobile", 35000, 58, 0.19),
            ("Laptop", "Laptop", 65000, 210, 1.85),
            ("Tablet", "Tablet", 32000, 82, 0.48),
            ("Other", "Other", 20000, 65, 0.90)
        };

        foreach (var (deviceType, label, replaceCost, co2, eWaste) in profiles)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO device_profiles (device_type, label, avg_replace_cost, co2_saved_kg, e_waste_kg)
                VALUES ($type, $label, $replace, $co2, $ewaste);
                """;
            cmd.Parameters.AddWithValue("$type", deviceType);
            cmd.Parameters.AddWithValue("$label", label);
            cmd.Parameters.AddWithValue("$replace", replaceCost);
            cmd.Parameters.AddWithValue("$co2", co2);
            cmd.Parameters.AddWithValue("$ewaste", eWaste);
            cmd.ExecuteNonQuery();
        }

        var issues = new[]
        {
            // Mobile
            ("Mobile", "screen", "Cracked Screen / Display", 2500, 6500, "2–4 hours"),
            ("Mobile", "battery", "Battery Drain / Swollen Battery", 1200, 2500, "1–2 hours"),
            ("Mobile", "charging", "Charging Port / Power Issue", 900, 2200, "2–3 hours"),
            ("Mobile", "liquid", "Liquid / Water Damage", 2000, 5500, "24–48 hours"),
            ("Mobile", "software", "OS Crash / Slow Performance", 600, 1500, "1–2 hours"),
            ("Mobile", "hardware", "Speaker / Camera / Button Fault", 1200, 3500, "2–4 hours"),
            ("Mobile", "other", "Other / Custom Issue", 1200, 4000, "24 hours"),

            // Laptop
            ("Laptop", "screen", "Broken Display / Hinges", 5500, 12500, "1–2 days"),
            ("Laptop", "battery", "Battery Replacement", 3000, 6500, "2–4 hours"),
            ("Laptop", "charging", "DC Jack / USB-C Power Issue", 2200, 5500, "1–2 days"),
            ("Laptop", "liquid", "Keyboard Spill / Liquid Damage", 4000, 9500, "2–3 days"),
            ("Laptop", "software", "Overheating / SSD / OS Cleanup", 1500, 3500, "4–8 hours"),
            ("Laptop", "hardware", "Keyboard / Trackpad / Fan Repair", 2200, 6000, "1 day"),
            ("Laptop", "other", "Other / Custom Issue", 2500, 7000, "1–2 days"),

            // Tablet
            ("Tablet", "screen", "Digitizer / Glass Screen Repair", 3200, 7500, "4–6 hours"),
            ("Tablet", "battery", "Battery Replacement", 2200, 4500, "3–5 hours"),
            ("Tablet", "charging", "Charging Port Repair", 1500, 3200, "3–5 hours"),
            ("Tablet", "liquid", "Liquid Damage Cleaning", 2500, 6000, "1–2 days"),
            ("Tablet", "software", "Boot Loop / Software Reset", 800, 2000, "2–3 hours"),
            ("Tablet", "hardware", "Audio / Home Button / Mic Issue", 1800, 4200, "4–8 hours"),
            ("Tablet", "other", "Other / Custom Issue", 2000, 5000, "1 day"),

            // Other
            ("Other", "screen", "Display / Panel Issue", 2000, 5500, "1–2 days"),
            ("Other", "battery", "Battery / Cell Replacement", 1200, 3200, "4–6 hours"),
            ("Other", "charging", "Power Supply / Port Repair", 1000, 2800, "4–8 hours"),
            ("Other", "liquid", "Corrosion / Moisture Cleaning", 1800, 4800, "1–2 days"),
            ("Other", "software", "Firmware / Diagnostics", 800, 2200, "3–5 hours"),
            ("Other", "hardware", "Mechanical / Port / Sensor Fix", 1500, 4000, "1 day"),
            ("Other", "other", "Other / Custom Issue", 1500, 4500, "1–2 days")
        };

        foreach (var (deviceType, issueKey, label, min, max, hours) in issues)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO repair_issues (device_type, issue_key, issue_label, min_cost, max_cost, turnaround_hours)
                VALUES ($type, $key, $label, $min, $max, $hours);
                """;
            cmd.Parameters.AddWithValue("$type", deviceType);
            cmd.Parameters.AddWithValue("$key", issueKey);
            cmd.Parameters.AddWithValue("$label", label);
            cmd.Parameters.AddWithValue("$min", min);
            cmd.Parameters.AddWithValue("$max", max);
            cmd.Parameters.AddWithValue("$hours", hours);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static void SeedRequestsIfEmpty(SqliteConnection conn)
    {
        using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM repair_requests;";
        var count = Convert.ToInt64(countCmd.ExecuteScalar());
        if (count > 0) return;

        InsertDemoRequests(conn);
    }

    private static void InsertDemoRequests(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        var demoRows = new[]
        {
            (
                "RIR-1041", "Aarav Sharma", "aarav.sharma@example.com", "Laptop", "Dell XPS 13 (2022)",
                "battery", "Battery Replacement",
                "Battery drains from 100% to 15% in under 45 minutes and laptop gets warm near the trackpad.",
                "Standard", 3000, 6500, 65000, 210, 1.85, "In Progress", "2026-12-09T10:15:00"
            ),
            (
                "RIR-1042", "Maya Patel", "maya.p@example.com", "Mobile", "iPhone 14",
                "screen", "Cracked Screen / Display",
                "Dropped phone on pavement. Glass is cracked in the top-left corner, touch still responds.",
                "Express", 3000, 7000, 35000, 58, 0.19, "Pending", "2026-12-10T14:40:00"
            ),
            (
                "RIR-1043", "Rohan Verma", "rohan.verma@example.com", "Tablet", "iPad Air 5th Gen",
                "charging", "Charging Port Repair",
                "USB-C cable sits loosely in the port and only charges when held at a specific angle.",
                "Standard", 1500, 3200, 32000, 82, 0.48, "Completed", "2026-12-07T09:20:00"
            ),
            (
                "RIR-1044", "Ananya Nair", "ananya.n@example.com", "Other", "Sony WH-1000XM5 Headphones",
                "hardware", "Mechanical / Port / Sensor Fix",
                "Right earcup hinge snapped slightly and audio cuts out intermittently when adjusting.",
                "Standard", 1500, 4000, 20000, 65, 0.90, "Pending", "2026-12-11T11:05:00"
            )
        };

        foreach (var row in demoRows)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO repair_requests (
                    id, customer_name, customer_email, device_type, device_model,
                    issue_key, issue_label, description, urgency, est_min, est_max,
                    replace_cost, co2_saved_kg, e_waste_kg, status, submitted_at
                )
                VALUES (
                    $id, $name, $email, $device, $model,
                    $issueKey, $issueLabel, $desc, $urgency, $min, $max,
                    $replace, $co2, $ewaste, $status, $submittedAt
                );
                """;
            cmd.Parameters.AddWithValue("$id", row.Item1);
            cmd.Parameters.AddWithValue("$name", row.Item2);
            cmd.Parameters.AddWithValue("$email", row.Item3);
            cmd.Parameters.AddWithValue("$device", row.Item4);
            cmd.Parameters.AddWithValue("$model", row.Item5);
            cmd.Parameters.AddWithValue("$issueKey", row.Item6);
            cmd.Parameters.AddWithValue("$issueLabel", row.Item7);
            cmd.Parameters.AddWithValue("$desc", row.Item8);
            cmd.Parameters.AddWithValue("$urgency", row.Item9);
            cmd.Parameters.AddWithValue("$min", row.Item10);
            cmd.Parameters.AddWithValue("$max", row.Item11);
            cmd.Parameters.AddWithValue("$replace", row.Item12);
            cmd.Parameters.AddWithValue("$co2", row.Item13);
            cmd.Parameters.AddWithValue("$ewaste", row.Item14);
            cmd.Parameters.AddWithValue("$status", row.Item15);
            cmd.Parameters.AddWithValue("$submittedAt", row.Item16);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public Dictionary<string, CatalogDeviceDto> GetCatalog()
    {
        using var conn = OpenConnection();

        var result = new Dictionary<string, CatalogDeviceDto>();

        using (var profileCmd = conn.CreateCommand())
        {
            profileCmd.CommandText = """
                SELECT device_type, label, avg_replace_cost, co2_saved_kg, e_waste_kg
                FROM device_profiles;
                """;
            using var reader = profileCmd.ExecuteReader();
            while (reader.Read())
            {
                var deviceType = reader.GetString(0);
                result[deviceType] = new CatalogDeviceDto(
                    deviceType,
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetDouble(4),
                    new Dictionary<string, CatalogIssueDto>()
                );
            }
        }

        using (var issueCmd = conn.CreateCommand())
        {
            issueCmd.CommandText = """
                SELECT device_type, issue_key, issue_label, min_cost, max_cost, turnaround_hours
                FROM repair_issues
                ORDER BY id ASC;
                """;
            using var reader = issueCmd.ExecuteReader();
            while (reader.Read())
            {
                var deviceType = reader.GetString(0);
                var issueKey = reader.GetString(1);
                if (result.TryGetValue(deviceType, out var device))
                {
                    device.Issues[issueKey] = new CatalogIssueDto(
                        issueKey,
                        reader.GetString(2),
                        reader.GetInt32(3),
                        reader.GetInt32(4),
                        reader.GetString(5)
                    );
                }
            }
        }

        return result;
    }

    public EstimateResult CalculateEstimate(string deviceType, string issueKey, string urgency)
    {
        using var conn = OpenConnection();

        var safeDevice = AllowedDeviceTypes.Contains(deviceType) ? deviceType : "Other";
        var safeUrgency = urgency == "Express" ? "Express" : "Standard";
        var expressFee = safeUrgency == "Express" ? 500 : 0;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.label, p.avg_replace_cost, p.co2_saved_kg, p.e_waste_kg,
                   i.issue_key, i.issue_label, i.min_cost, i.max_cost, i.turnaround_hours
            FROM device_profiles p
            JOIN repair_issues i ON i.device_type = p.device_type
            WHERE p.device_type = $device AND i.issue_key = $issueKey
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$device", safeDevice);
        cmd.Parameters.AddWithValue("$issueKey", issueKey);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            // Fallback to 'other' issue for that device if unknown issueKey was sent
            reader.Close();
            cmd.Parameters["$issueKey"].Value = "other";
            using var fallbackReader = cmd.ExecuteReader();
            if (!fallbackReader.Read())
            {
                throw new InvalidOperationException($"Pricing profile missing for {safeDevice}.");
            }
            return BuildEstimate(fallbackReader, safeDevice, safeUrgency, expressFee);
        }

        return BuildEstimate(reader, safeDevice, safeUrgency, expressFee);
    }

    private static EstimateResult BuildEstimate(SqliteDataReader reader, string deviceType, string urgency, int expressFee)
    {
        var deviceLabel = reader.GetString(0);
        var replaceCost = reader.GetInt32(1);
        var co2Saved = reader.GetInt32(2);
        var eWaste = reader.GetDouble(3);
        var resolvedIssueKey = reader.GetString(4);
        var issueLabel = reader.GetString(5);
        var min = reader.GetInt32(6) + expressFee;
        var max = reader.GetInt32(7) + expressFee;
        var turnaround = urgency == "Express" ? "Same Day / Priority" : reader.GetString(8);

        var avgRepair = (int)Math.Round((min + max) / 2.0);
        var moneySaved = Math.Max(0, replaceCost - avgRepair);
        var savingsPercent = replaceCost > 0 ? (int)Math.Round((moneySaved / (double)replaceCost) * 100) : 0;

        return new EstimateResult(
            deviceType,
            deviceLabel,
            resolvedIssueKey,
            issueLabel,
            urgency,
            min,
            max,
            avgRepair,
            replaceCost,
            moneySaved,
            savingsPercent,
            co2Saved,
            eWaste,
            turnaround
        );
    }

    public virtual DashboardResponse GetRequests(string? search, string? deviceType, string? status)
    {
        using var conn = OpenConnection();

        // 1. Compute live KPI stats across ALL rows in repair_requests
        DashboardStats stats;
        using (var statsCmd = conn.CreateCommand())
        {
            statsCmd.CommandText = """
                SELECT
                    COUNT(*) AS total,
                    COALESCE(SUM(CASE WHEN status = 'Pending' THEN 1 ELSE 0 END), 0) AS pending_count,
                    COALESCE(SUM(CASE WHEN status = 'In Progress' THEN 1 ELSE 0 END), 0) AS progress_count,
                    COALESCE(SUM(CASE WHEN status = 'Completed' THEN 1 ELSE 0 END), 0) AS completed_count,
                    COALESCE(SUM(MAX(0, replace_cost - CAST(ROUND((est_min + est_max) / 2.0) AS INTEGER))), 0) AS total_saved,
                    COALESCE(SUM(co2_saved_kg), 0) AS total_co2,
                    COALESCE(SUM(e_waste_kg), 0.0) AS total_ewaste
                FROM repair_requests;
                """;
            using var reader = statsCmd.ExecuteReader();
            reader.Read();
            stats = new DashboardStats(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                Math.Round(reader.GetDouble(6), 2)
            );
        }

        // 2. Fetch filtered rows
        var requests = new List<RepairRequestRecord>();
        using (var listCmd = conn.CreateCommand())
        {
            var conditions = new List<string>();
            if (!string.IsNullOrWhiteSpace(deviceType) && deviceType != "All")
            {
                conditions.Add("device_type = $deviceType");
                listCmd.Parameters.AddWithValue("$deviceType", deviceType);
            }
            if (!string.IsNullOrWhiteSpace(status) && status != "All")
            {
                conditions.Add("status = $status");
                listCmd.Parameters.AddWithValue("$status", status);
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                conditions.Add("""
                    (
                        LOWER(id) LIKE $q OR
                        LOWER(customer_name) LIKE $q OR
                        LOWER(customer_email) LIKE $q OR
                        LOWER(device_type) LIKE $q OR
                        LOWER(device_model) LIKE $q OR
                        LOWER(issue_label) LIKE $q OR
                        LOWER(description) LIKE $q
                    )
                    """);
                listCmd.Parameters.AddWithValue("$q", $"%{search.Trim().ToLowerInvariant()}%");
            }

            var whereClause = conditions.Count > 0 ? $"WHERE {string.Join(" AND ", conditions)}" : string.Empty;
            listCmd.CommandText = $"""
                SELECT {RequestColumns}
                FROM repair_requests
                {whereClause}
                ORDER BY submitted_at DESC, id DESC;
                """;

            using var reader = listCmd.ExecuteReader();
            while (reader.Read())
            {
                requests.Add(MapRecord(reader));
            }
        }

        return new DashboardResponse(stats, requests);
    }

    public virtual RepairRequestRecord? GetRequestById(string id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RequestColumns}
            FROM repair_requests
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapRecord(reader) : null;
    }

    public virtual RepairRequestRecord CreateRequest(CreateRepairRequestDto dto, TechnicianPublic? tech = null, bool autoAssigned = false, CustomerPublic? customer = null)
    {
        var estimate = CalculateEstimate(dto.DeviceType, dto.IssueKey, dto.Urgency);
        var submittedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss");

        using var conn = OpenConnection();

        // Generate a collision-free sequential ticket ID (RIR-1045, RIR-1046, ...)
        var nextNum = 1041;
        using (var maxCmd = conn.CreateCommand())
        {
            maxCmd.CommandText = """
                SELECT COALESCE(MAX(CAST(SUBSTR(id, 5) AS INTEGER)), 1040)
                FROM repair_requests
                WHERE id LIKE 'RIR-%';
                """;
            nextNum = Convert.ToInt32(maxCmd.ExecuteScalar()) + 1;
        }

        var ticketId = $"RIR-{nextNum}";

        var customerPhone = customer is null ? null : "+91" + customer.Phone;
        var customerAddress = customer is null ? null : $"{customer.Address}, {customer.City} - {customer.Pincode}";

        var aiSummary = string.IsNullOrWhiteSpace(dto.AiDiagnosisSummary)
            ? null
            : dto.AiDiagnosisSummary.Trim();

        using var insertCmd = conn.CreateCommand();
        insertCmd.CommandText = """
            INSERT INTO repair_requests (
                id, customer_name, customer_email, device_type, device_model,
                issue_key, issue_label, description, urgency, est_min, est_max,
                replace_cost, co2_saved_kg, e_waste_kg, status, submitted_at, ai_diagnosis,
                technician_id, technician_name, tech_auto_assigned,
                customer_id, customer_phone, customer_address
            )
            VALUES (
                $id, $name, $email, $device, $model,
                $issueKey, $issueLabel, $desc, $urgency, $min, $max,
                $replace, $co2, $ewaste, 'Pending', $submittedAt, $aiDiagnosis,
                $techId, $techName, $techAuto,
                $custId, $custPhone, $custAddress
            );
            """;
        insertCmd.Parameters.AddWithValue("$id", ticketId);
        insertCmd.Parameters.AddWithValue("$name", dto.CustomerName.Trim());
        insertCmd.Parameters.AddWithValue("$email", dto.CustomerEmail.Trim());
        insertCmd.Parameters.AddWithValue("$device", estimate.DeviceType);
        insertCmd.Parameters.AddWithValue("$model", dto.DeviceModel.Trim());
        insertCmd.Parameters.AddWithValue("$issueKey", estimate.IssueKey);
        insertCmd.Parameters.AddWithValue("$issueLabel", estimate.IssueLabel);
        insertCmd.Parameters.AddWithValue("$desc", dto.Description.Trim());
        insertCmd.Parameters.AddWithValue("$urgency", estimate.Urgency);
        insertCmd.Parameters.AddWithValue("$min", estimate.Min);
        insertCmd.Parameters.AddWithValue("$max", estimate.Max);
        insertCmd.Parameters.AddWithValue("$replace", estimate.ReplaceCost);
        insertCmd.Parameters.AddWithValue("$co2", estimate.Co2SavedKg);
        insertCmd.Parameters.AddWithValue("$ewaste", estimate.EWasteKg);
        insertCmd.Parameters.AddWithValue("$submittedAt", submittedAt);
        insertCmd.Parameters.AddWithValue("$aiDiagnosis", (object?)aiSummary ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("$techId", (object?)tech?.Id ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("$techName", (object?)tech?.Name ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("$techAuto", tech is not null && autoAssigned ? 1 : 0);
        insertCmd.Parameters.AddWithValue("$custId", (object?)customer?.Id ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("$custPhone", (object?)customerPhone ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("$custAddress", (object?)customerAddress ?? DBNull.Value);
        insertCmd.ExecuteNonQuery();

        return new RepairRequestRecord(
            ticketId,
            dto.CustomerName.Trim(),
            dto.CustomerEmail.Trim(),
            estimate.DeviceType,
            dto.DeviceModel.Trim(),
            estimate.IssueKey,
            estimate.IssueLabel,
            dto.Description.Trim(),
            estimate.Urgency,
            estimate.Min,
            estimate.Max,
            estimate.ReplaceCost,
            estimate.Co2SavedKg,
            estimate.EWasteKg,
            "Pending",
            submittedAt,
            aiSummary,
            tech?.Id,
            tech?.Name,
            tech is not null && autoAssigned,
            customer?.Id,
            customerPhone,
            customerAddress
        );
    }

    public virtual RepairRequestRecord? UpdateStatus(string id, string status)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE repair_requests SET status = $status WHERE id = $id;";
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$id", id);

        var affected = cmd.ExecuteNonQuery();
        if (affected == 0) return null;

        return GetRequestById(id);
    }

    public virtual bool DeleteRequest(string id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM repair_requests WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public virtual void ResetDemoRequests()
    {
        using var conn = OpenConnection();
        using (var delCmd = conn.CreateCommand())
        {
            delCmd.CommandText = "DELETE FROM repair_requests;";
            delCmd.ExecuteNonQuery();
        }
        InsertDemoRequests(conn);
    }

    // ---------------------------------------------------------------
    // Technicians: registration, directory, auto-assignment, job inbox
    // ---------------------------------------------------------------
    public static readonly string[] AllowedTechServices =
        ["AC", "Refrigerator", "Washing Machine", "Mobile", "Laptop", "TV", "Microwave", "General Appliance"];

    private const string TechColumns = "id, name, phone, email, service, area, address, details, pw_salt, pw_hash";

    private const string RequestColumns = """
        id, customer_name, customer_email, device_type, device_model,
        issue_key, issue_label, description, urgency, est_min, est_max,
        replace_cost, co2_saved_kg, e_waste_kg, status, submitted_at, ai_diagnosis,
        technician_id, technician_name, tech_auto_assigned,
        customer_id, customer_phone, customer_address
        """;

    // Which technician specialities can handle which device type ("Other" accepts everyone)
    public static bool TechnicianHandlesDevice(TechnicianPublic tech, string deviceType)
    {
        var service = tech.Services.Length > 0 ? tech.Services[0] : string.Empty;
        return deviceType switch
        {
            "Mobile" => service == "Mobile",
            "Tablet" => service is "Mobile" or "Laptop",
            "Laptop" => service == "Laptop",
            _ => true
        };
    }

    public static string NormalizePhone(string? raw)
    {
        var digits = new string((raw ?? string.Empty).Where(char.IsDigit).ToArray());
        return digits.Length > 10 ? digits[^10..] : digits;
    }

    private static object DbText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static TechnicianAuthRow MapTechnician(SqliteDataReader r) => new(
        new TechnicianPublic(
            r.GetString(0),
            r.GetString(1),
            r.GetString(5),
            [r.GetString(4)],
            "+91" + r.GetString(2),
            r.IsDBNull(6) ? null : r.GetString(6),
            r.IsDBNull(7) ? null : r.GetString(7)
        ),
        r.IsDBNull(3) ? null : r.GetString(3),
        r.GetString(8),
        r.GetString(9)
    );

    // Returns null when the phone number is already registered
    public virtual TechnicianPublic? RegisterTechnician(RegisterTechnicianDto dto, string salt, string hash)
    {
        var phone = NormalizePhone(dto.Phone);
        var id = "TECH-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO technicians (id, name, phone, email, service, area, address, details, pw_salt, pw_hash, created_at)
            VALUES ($id, $name, $phone, $email, $service, $area, $address, $details, $salt, $hash, $created);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", dto.Name.Trim());
        cmd.Parameters.AddWithValue("$phone", phone);
        cmd.Parameters.AddWithValue("$email", DbText(dto.Email));
        cmd.Parameters.AddWithValue("$service", dto.Service.Trim());
        cmd.Parameters.AddWithValue("$area", dto.Area.Trim());
        cmd.Parameters.AddWithValue("$address", DbText(dto.Address));
        cmd.Parameters.AddWithValue("$details", DbText(dto.Details));
        cmd.Parameters.AddWithValue("$salt", salt);
        cmd.Parameters.AddWithValue("$hash", hash);
        cmd.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss"));

        try
        {
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            return null; // UNIQUE(phone) violation
        }

        return new TechnicianPublic(
            id,
            dto.Name.Trim(),
            dto.Area.Trim(),
            [dto.Service.Trim()],
            "+91" + phone,
            string.IsNullOrWhiteSpace(dto.Address) ? null : dto.Address.Trim(),
            string.IsNullOrWhiteSpace(dto.Details) ? null : dto.Details.Trim()
        );
    }

    public virtual List<TechnicianPublic> GetTechnicians(string? deviceType)
    {
        var list = new List<TechnicianPublic>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {TechColumns} FROM technicians ORDER BY name COLLATE NOCASE;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var profile = MapTechnician(reader).Profile;
            if (string.IsNullOrWhiteSpace(deviceType) || deviceType == "All" ||
                TechnicianHandlesDevice(profile, deviceType))
            {
                list.Add(profile);
            }
        }
        return list;
    }

    public virtual TechnicianAuthRow? GetTechnicianAuthByPhone(string phone)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {TechColumns} FROM technicians WHERE phone = $phone LIMIT 1;";
        cmd.Parameters.AddWithValue("$phone", NormalizePhone(phone));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapTechnician(reader) : null;
    }

    public virtual TechnicianAuthRow? GetTechnicianAuthById(string id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {TechColumns} FROM technicians WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapTechnician(reader) : null;
    }

    // "Best available" = a technician whose speciality fits the device and who has the fewest
    // open jobs right now; ties are broken randomly. Returns null when nobody fits.
    public virtual TechnicianPublic? PickBestTechnician(string deviceType)
    {
        var candidates = GetTechnicians(deviceType);
        if (candidates.Count == 0) return null;

        var openJobs = new Dictionary<string, int>();
        using (var conn = OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT technician_id, COUNT(*)
                FROM repair_requests
                WHERE technician_id IS NOT NULL AND status != 'Completed'
                GROUP BY technician_id;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) openJobs[reader.GetString(0)] = reader.GetInt32(1);
        }

        var fewest = candidates.Min(c => openJobs.GetValueOrDefault(c.Id));
        var best = candidates.Where(c => openJobs.GetValueOrDefault(c.Id) == fewest).ToList();
        return best[Random.Shared.Next(best.Count)];
    }

    public virtual List<TechnicianJob> GetTechnicianJobs(string technicianId)
    {
        var jobs = new List<TechnicianJob>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RequestColumns}, tech_seen
            FROM repair_requests
            WHERE technician_id = $id
            ORDER BY submitted_at DESC;
            """;
        cmd.Parameters.AddWithValue("$id", technicianId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            jobs.Add(new TechnicianJob(MapRecord(reader), reader.GetInt32(23) == 0));
        }
        return jobs;
    }

    public virtual void MarkTechnicianJobsSeen(string technicianId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE repair_requests SET tech_seen = 1 WHERE technician_id = $id AND tech_seen = 0;";
        cmd.Parameters.AddWithValue("$id", technicianId);
        cmd.ExecuteNonQuery();
    }

    // Removes the listing; open jobs go back to "unassigned" so the admin can reassign them
    public virtual bool DeleteTechnician(string technicianId)
    {
        using var conn = OpenConnection();
        using (var unassign = conn.CreateCommand())
        {
            unassign.CommandText = """
                UPDATE repair_requests
                SET technician_id = NULL, technician_name = NULL, tech_auto_assigned = 0, tech_seen = 0
                WHERE technician_id = $id AND status != 'Completed';
                """;
            unassign.Parameters.AddWithValue("$id", technicianId);
            unassign.ExecuteNonQuery();
        }

        using var del = conn.CreateCommand();
        del.CommandText = "DELETE FROM technicians WHERE id = $id;";
        del.Parameters.AddWithValue("$id", technicianId);
        return del.ExecuteNonQuery() > 0;
    }

    // ---------------------------------------------------------------
    // Customers: registration, sign-in, profile, own requests
    // ---------------------------------------------------------------
    private const string CustomerColumns = "id, name, phone, email, address, city, pincode, created_at, pw_salt, pw_hash";

    private static CustomerAuthRow MapCustomer(SqliteDataReader r) => new(
        new CustomerPublic(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetString(7)
        ),
        r.GetString(8),
        r.GetString(9)
    );

    // True when the phone number or email belongs to a customer other than exceptId
    private static string? FindCustomerConflict(SqliteConnection conn, string phone, string email, string? exceptId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT phone, email FROM customers
            WHERE (phone = $phone OR LOWER(email) = $email) AND id != $except;
            """;
        cmd.Parameters.AddWithValue("$phone", phone);
        cmd.Parameters.AddWithValue("$email", email.ToLowerInvariant());
        cmd.Parameters.AddWithValue("$except", exceptId ?? string.Empty);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return reader.GetString(0) == phone
            ? "This phone number is already registered. Please sign in instead."
            : "This email address is already registered. Please sign in instead.";
    }

    // Returns the new customer, or an error message when the phone/email is already taken
    public virtual (CustomerPublic? Customer, string? Error) RegisterCustomer(RegisterCustomerDto dto, string salt, string hash)
    {
        var phone = NormalizePhone(dto.Phone);
        var email = dto.Email.Trim();
        var id = "CUST-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var createdAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss");

        using var conn = OpenConnection();
        var conflict = FindCustomerConflict(conn, phone, email, null);
        if (conflict is not null) return (null, conflict);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO customers (id, name, phone, email, address, city, pincode, pw_salt, pw_hash, created_at)
            VALUES ($id, $name, $phone, $email, $address, $city, $pincode, $salt, $hash, $created);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", dto.Name.Trim());
        cmd.Parameters.AddWithValue("$phone", phone);
        cmd.Parameters.AddWithValue("$email", email);
        cmd.Parameters.AddWithValue("$address", dto.Address.Trim());
        cmd.Parameters.AddWithValue("$city", dto.City.Trim());
        cmd.Parameters.AddWithValue("$pincode", dto.Pincode.Trim());
        cmd.Parameters.AddWithValue("$salt", salt);
        cmd.Parameters.AddWithValue("$hash", hash);
        cmd.Parameters.AddWithValue("$created", createdAt);

        try
        {
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            return (null, "This phone number or email is already registered. Please sign in instead.");
        }

        return (new CustomerPublic(id, dto.Name.Trim(), phone, email, dto.Address.Trim(), dto.City.Trim(), dto.Pincode.Trim(), createdAt), null);
    }

    // identifier = 10-digit phone number or email address
    public virtual CustomerAuthRow? GetCustomerAuthByIdentifier(string identifier)
    {
        var id = (identifier ?? string.Empty).Trim();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        if (id.Contains('@'))
        {
            cmd.CommandText = $"SELECT {CustomerColumns} FROM customers WHERE LOWER(email) = $email LIMIT 1;";
            cmd.Parameters.AddWithValue("$email", id.ToLowerInvariant());
        }
        else
        {
            cmd.CommandText = $"SELECT {CustomerColumns} FROM customers WHERE phone = $phone LIMIT 1;";
            cmd.Parameters.AddWithValue("$phone", NormalizePhone(id));
        }
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapCustomer(reader) : null;
    }

    public virtual CustomerAuthRow? GetCustomerAuthById(string id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {CustomerColumns} FROM customers WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapCustomer(reader) : null;
    }

    // Returns the updated profile, null when the customer is gone, or an error when phone/email is taken
    public virtual (CustomerPublic? Customer, string? Error) UpdateCustomer(string id, UpdateCustomerDto dto)
    {
        var phone = NormalizePhone(dto.Phone);
        var email = dto.Email.Trim();

        using var conn = OpenConnection();
        var conflict = FindCustomerConflict(conn, phone, email, id);
        if (conflict is not null)
            return (null, conflict.Replace(" Please sign in instead.", " Please use a different one."));

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE customers
                SET name = $name, phone = $phone, email = $email, address = $address, city = $city, pincode = $pincode
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", dto.Name.Trim());
            cmd.Parameters.AddWithValue("$phone", phone);
            cmd.Parameters.AddWithValue("$email", email);
            cmd.Parameters.AddWithValue("$address", dto.Address.Trim());
            cmd.Parameters.AddWithValue("$city", dto.City.Trim());
            cmd.Parameters.AddWithValue("$pincode", dto.Pincode.Trim());
            try
            {
                if (cmd.ExecuteNonQuery() == 0) return (null, null);
            }
            catch (SqliteException)
            {
                return (null, "This phone number or email is already registered to another account.");
            }
        }

        return (GetCustomerAuthById(id)?.Profile, null);
    }

    // A customer's own repair requests, newest first
    public virtual List<RepairRequestRecord> GetCustomerRequests(string customerId)
    {
        var list = new List<RepairRequestRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RequestColumns}
            FROM repair_requests
            WHERE customer_id = $id
            ORDER BY submitted_at DESC, id DESC;
            """;
        cmd.Parameters.AddWithValue("$id", customerId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(MapRecord(reader));
        return list;
    }

    private static RepairRequestRecord MapRecord(SqliteDataReader reader)
    {
        return new RepairRequestRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetDouble(13),
            reader.GetString(14),
            reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            !reader.IsDBNull(19) && reader.GetInt32(19) == 1,
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : reader.GetString(22)
        );
    }
}

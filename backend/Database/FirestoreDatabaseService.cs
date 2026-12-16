using System.Security.Cryptography;
using System.Text;
using Google.Cloud.Firestore;
using Google.Cloud.Firestore.V1;
using RepairApi.Models;

namespace RepairApi.Database;

/// <summary>
/// Stores customers, technicians and repair requests in Firebase Firestore so they survive every
/// restart and redeploy. The device catalog and price estimates stay in the (re-seeded) SQLite file.
/// Only used when FIREBASE_PROJECT_ID and FIREBASE_SERVICE_ACCOUNT are set.
/// </summary>
public class FirestoreDatabaseService : DatabaseService
{
    private readonly FirestoreDb _fs;

    public FirestoreDatabaseService(string catalogDatabasePath, string projectId, string serviceAccountJson)
        : base(catalogDatabasePath)
    {
        var client = new FirestoreClientBuilder { JsonCredentials = serviceAccountJson }.Build();
        _fs = FirestoreDb.Create(projectId, client);
    }

    public override string Provider => "firestore";

    public override void Initialize(bool seedDemoRequests)
    {
        // Catalog tables only; demo tickets are never written to the permanent database
        base.Initialize(false);

        try
        {
            _fs.Collection("meta").Document("ticketCounter").GetSnapshotAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Cannot reach Firestore. Check FIREBASE_PROJECT_ID and FIREBASE_SERVICE_ACCOUNT, and that a Firestore database was created in the Firebase console. " + ex.Message,
                ex);
        }
    }

    // ---------------- helpers ----------------

    private static string Str(DocumentSnapshot d, string field) =>
        d.TryGetValue<string>(field, out var v) && v is not null ? v : string.Empty;

    private static string? StrN(DocumentSnapshot d, string field) =>
        d.TryGetValue<string>(field, out var v) ? v : null;

    private static long Lng(DocumentSnapshot d, string field) =>
        d.TryGetValue<long>(field, out var v) ? v : 0L;

    private static double Dbl(DocumentSnapshot d, string field) =>
        d.TryGetValue<double>(field, out var v) ? v : 0.0;

    private static bool Bool(DocumentSnapshot d, string field) =>
        d.TryGetValue<bool>(field, out var v) && v;

    private static void Put(Dictionary<string, object> map, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) map[key] = value.Trim();
    }

    // Safe document id for an email address
    private static string Key(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Trim().ToLowerInvariant())));

    private static RepairRequestRecord ToRequest(DocumentSnapshot d) => new(
        d.Id,
        Str(d, "customerName"),
        Str(d, "customerEmail"),
        Str(d, "deviceType"),
        Str(d, "deviceModel"),
        Str(d, "issueKey"),
        Str(d, "issueLabel"),
        Str(d, "description"),
        Str(d, "urgency"),
        (int)Lng(d, "estMin"),
        (int)Lng(d, "estMax"),
        (int)Lng(d, "replaceCost"),
        (int)Lng(d, "co2SavedKg"),
        Dbl(d, "eWasteKg"),
        Str(d, "status"),
        Str(d, "submittedAt"),
        StrN(d, "aiDiagnosis"),
        StrN(d, "technicianId"),
        StrN(d, "technicianName"),
        Bool(d, "techAutoAssigned"),
        StrN(d, "customerId"),
        StrN(d, "customerPhone"),
        StrN(d, "customerAddress")
    );

    private static CustomerAuthRow ToCustomer(DocumentSnapshot d) => new(
        new CustomerPublic(
            d.Id,
            Str(d, "name"),
            Str(d, "phone"),
            Str(d, "email"),
            Str(d, "address"),
            Str(d, "city"),
            Str(d, "pincode"),
            Str(d, "createdAt")
        ),
        Str(d, "pwSalt"),
        Str(d, "pwHash")
    );

    private static TechnicianAuthRow ToTechnician(DocumentSnapshot d) => new(
        new TechnicianPublic(
            d.Id,
            Str(d, "name"),
            Str(d, "area"),
            new[] { Str(d, "service") },
            "+91" + Str(d, "phone"),
            StrN(d, "address"),
            StrN(d, "details")
        ),
        StrN(d, "email"),
        Str(d, "pwSalt"),
        Str(d, "pwHash")
    );

    private List<RepairRequestRecord> AllRequests() =>
        _fs.Collection("requests").GetSnapshotAsync().GetAwaiter().GetResult()
            .Documents.Select(ToRequest).ToList();

    // ---------------- repair requests ----------------

    public override DashboardResponse GetRequests(string? search, string? deviceType, string? status)
    {
        var all = AllRequests();

        var stats = new DashboardStats(
            all.Count,
            all.Count(r => r.Status == "Pending"),
            all.Count(r => r.Status == "In Progress"),
            all.Count(r => r.Status == "Completed"),
            all.Sum(r => (long)Math.Max(0, r.ReplaceCost - (int)Math.Round((r.EstMin + r.EstMax) / 2.0, MidpointRounding.AwayFromZero))),
            all.Sum(r => (long)r.Co2SavedKg),
            Math.Round(all.Sum(r => r.EWasteKg), 2)
        );

        IEnumerable<RepairRequestRecord> filtered = all;
        if (!string.IsNullOrWhiteSpace(deviceType) && deviceType != "All")
            filtered = filtered.Where(r => r.DeviceType == deviceType);
        if (!string.IsNullOrWhiteSpace(status) && status != "All")
            filtered = filtered.Where(r => r.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim().ToLowerInvariant();
            filtered = filtered.Where(r =>
                r.Id.ToLowerInvariant().Contains(q) ||
                r.CustomerName.ToLowerInvariant().Contains(q) ||
                r.CustomerEmail.ToLowerInvariant().Contains(q) ||
                r.DeviceType.ToLowerInvariant().Contains(q) ||
                r.DeviceModel.ToLowerInvariant().Contains(q) ||
                r.IssueLabel.ToLowerInvariant().Contains(q) ||
                r.Description.ToLowerInvariant().Contains(q));
        }

        var list = filtered
            .OrderByDescending(r => r.SubmittedAt, StringComparer.Ordinal)
            .ThenByDescending(r => r.Id, StringComparer.Ordinal)
            .ToList();

        return new DashboardResponse(stats, list);
    }

    public override RepairRequestRecord? GetRequestById(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/')) return null;
        var snap = _fs.Collection("requests").Document(id).GetSnapshotAsync().GetAwaiter().GetResult();
        return snap.Exists ? ToRequest(snap) : null;
    }

    public override RepairRequestRecord CreateRequest(CreateRepairRequestDto dto, TechnicianPublic? tech, bool autoAssigned, CustomerPublic? customer)
    {
        var estimate = CalculateEstimate(dto.DeviceType, dto.IssueKey, dto.Urgency);
        var submittedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss");

        // Sequential ticket numbers (RIR-1041, RIR-1042, ...) from a counter document
        var counterRef = _fs.Collection("meta").Document("ticketCounter");
        var nextNum = _fs.RunTransactionAsync<long>(async tx =>
        {
            var snap = await tx.GetSnapshotAsync(counterRef);
            long last = 1040;
            if (snap.Exists && snap.TryGetValue<long>("last", out var stored)) last = stored;
            var next = last + 1;
            tx.Set(counterRef, new Dictionary<string, object> { ["last"] = next });
            return next;
        }).GetAwaiter().GetResult();

        var ticketId = $"RIR-{nextNum}";
        var customerPhone = customer is null ? null : "+91" + customer.Phone;
        var customerAddress = customer is null ? null : $"{customer.Address}, {customer.City} - {customer.Pincode}";
        var aiSummary = string.IsNullOrWhiteSpace(dto.AiDiagnosisSummary) ? null : dto.AiDiagnosisSummary.Trim();
        var techAuto = tech is not null && autoAssigned;

        var data = new Dictionary<string, object>
        {
            ["customerName"] = dto.CustomerName.Trim(),
            ["customerEmail"] = dto.CustomerEmail.Trim(),
            ["deviceType"] = estimate.DeviceType,
            ["deviceModel"] = dto.DeviceModel.Trim(),
            ["issueKey"] = estimate.IssueKey,
            ["issueLabel"] = estimate.IssueLabel,
            ["description"] = dto.Description.Trim(),
            ["urgency"] = estimate.Urgency,
            ["estMin"] = estimate.Min,
            ["estMax"] = estimate.Max,
            ["replaceCost"] = estimate.ReplaceCost,
            ["co2SavedKg"] = estimate.Co2SavedKg,
            ["eWasteKg"] = estimate.EWasteKg,
            ["status"] = "Pending",
            ["submittedAt"] = submittedAt,
            ["techAutoAssigned"] = techAuto,
            ["techSeen"] = false
        };
        Put(data, "aiDiagnosis", aiSummary);
        Put(data, "technicianId", tech?.Id);
        Put(data, "technicianName", tech?.Name);
        Put(data, "customerId", customer?.Id);
        Put(data, "customerPhone", customerPhone);
        Put(data, "customerAddress", customerAddress);

        _fs.Collection("requests").Document(ticketId).SetAsync(data).GetAwaiter().GetResult();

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
            techAuto,
            customer?.Id,
            customerPhone,
            customerAddress
        );
    }

    public override RepairRequestRecord? UpdateStatus(string id, string status)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/')) return null;
        var docRef = _fs.Collection("requests").Document(id);
        var snap = docRef.GetSnapshotAsync().GetAwaiter().GetResult();
        if (!snap.Exists) return null;

        docRef.UpdateAsync("status", status).GetAwaiter().GetResult();
        return GetRequestById(id);
    }

    public override bool DeleteRequest(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/')) return false;
        var docRef = _fs.Collection("requests").Document(id);
        var snap = docRef.GetSnapshotAsync().GetAwaiter().GetResult();
        if (!snap.Exists) return false;

        docRef.DeleteAsync().GetAwaiter().GetResult();
        return true;
    }

    // Demo data is never written to the permanent database, so there is nothing to reset
    public override void ResetDemoRequests()
    {
    }

    // ---------------- technicians ----------------

    public override TechnicianPublic? RegisterTechnician(RegisterTechnicianDto dto, string salt, string hash)
    {
        var phone = NormalizePhone(dto.Phone);
        var id = "TECH-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var techRef = _fs.Collection("technicians").Document(id);
        var phoneRef = _fs.Collection("technicianPhones").Document(phone);

        var data = new Dictionary<string, object>
        {
            ["name"] = dto.Name.Trim(),
            ["phone"] = phone,
            ["service"] = dto.Service.Trim(),
            ["area"] = dto.Area.Trim(),
            ["pwSalt"] = salt,
            ["pwHash"] = hash,
            ["createdAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss")
        };
        Put(data, "email", dto.Email);
        Put(data, "address", dto.Address);
        Put(data, "details", dto.Details);

        var taken = _fs.RunTransactionAsync<bool>(async tx =>
        {
            var existing = await tx.GetSnapshotAsync(phoneRef);
            if (existing.Exists) return true;
            tx.Create(techRef, data);
            tx.Set(phoneRef, new Dictionary<string, object> { ["id"] = id });
            return false;
        }).GetAwaiter().GetResult();

        if (taken) return null;

        return new TechnicianPublic(
            id,
            dto.Name.Trim(),
            dto.Area.Trim(),
            new[] { dto.Service.Trim() },
            "+91" + phone,
            string.IsNullOrWhiteSpace(dto.Address) ? null : dto.Address.Trim(),
            string.IsNullOrWhiteSpace(dto.Details) ? null : dto.Details.Trim()
        );
    }

    public override List<TechnicianPublic> GetTechnicians(string? deviceType)
    {
        var snapshot = _fs.Collection("technicians").GetSnapshotAsync().GetAwaiter().GetResult();
        var all = snapshot.Documents.Select(d => ToTechnician(d).Profile).ToList();

        return all
            .Where(t => string.IsNullOrWhiteSpace(deviceType) || deviceType == "All" || TechnicianHandlesDevice(t, deviceType))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public override TechnicianAuthRow? GetTechnicianAuthByPhone(string phone)
    {
        var snap = _fs.Collection("technicians")
            .WhereEqualTo("phone", NormalizePhone(phone))
            .Limit(1)
            .GetSnapshotAsync().GetAwaiter().GetResult();
        return snap.Documents.Count > 0 ? ToTechnician(snap.Documents[0]) : null;
    }

    public override TechnicianAuthRow? GetTechnicianAuthById(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/')) return null;
        var snap = _fs.Collection("technicians").Document(id).GetSnapshotAsync().GetAwaiter().GetResult();
        return snap.Exists ? ToTechnician(snap) : null;
    }

    public override TechnicianPublic? PickBestTechnician(string deviceType)
    {
        var candidates = GetTechnicians(deviceType);
        if (candidates.Count == 0) return null;

        var openJobs = AllRequests()
            .Where(r => r.TechnicianId is not null && r.Status != "Completed")
            .GroupBy(r => r.TechnicianId!)
            .ToDictionary(g => g.Key, g => g.Count());

        var fewest = candidates.Min(c => openJobs.GetValueOrDefault(c.Id));
        var best = candidates.Where(c => openJobs.GetValueOrDefault(c.Id) == fewest).ToList();
        return best[Random.Shared.Next(best.Count)];
    }

    public override List<TechnicianJob> GetTechnicianJobs(string technicianId)
    {
        var snap = _fs.Collection("requests")
            .WhereEqualTo("technicianId", technicianId)
            .GetSnapshotAsync().GetAwaiter().GetResult();

        return snap.Documents
            .Select(d => new TechnicianJob(ToRequest(d), !Bool(d, "techSeen")))
            .OrderByDescending(j => j.Ticket.SubmittedAt, StringComparer.Ordinal)
            .ToList();
    }

    public override void MarkTechnicianJobsSeen(string technicianId)
    {
        var snap = _fs.Collection("requests")
            .WhereEqualTo("technicianId", technicianId)
            .GetSnapshotAsync().GetAwaiter().GetResult();

        var unseen = snap.Documents.Where(d => !Bool(d, "techSeen")).ToList();
        if (unseen.Count == 0) return;

        var batch = _fs.StartBatch();
        foreach (var d in unseen)
        {
            batch.Update(d.Reference, new Dictionary<string, object> { ["techSeen"] = true });
        }
        batch.CommitAsync().GetAwaiter().GetResult();
    }

    // Removes the listing; open jobs go back to "unassigned" so the admin can reassign them
    public override bool DeleteTechnician(string technicianId)
    {
        if (string.IsNullOrWhiteSpace(technicianId) || technicianId.Contains('/')) return false;

        var techRef = _fs.Collection("technicians").Document(technicianId);
        var techSnap = techRef.GetSnapshotAsync().GetAwaiter().GetResult();
        if (!techSnap.Exists) return false;

        var jobs = _fs.Collection("requests")
            .WhereEqualTo("technicianId", technicianId)
            .GetSnapshotAsync().GetAwaiter().GetResult();

        var batch = _fs.StartBatch();
        foreach (var d in jobs.Documents.Where(x => Str(x, "status") != "Completed"))
        {
            batch.Update(d.Reference, new Dictionary<string, object>
            {
                ["technicianId"] = FieldValue.Delete,
                ["technicianName"] = FieldValue.Delete,
                ["techAutoAssigned"] = false,
                ["techSeen"] = false
            });
        }
        batch.Delete(techRef);
        var phone = Str(techSnap, "phone");
        if (!string.IsNullOrEmpty(phone))
        {
            batch.Delete(_fs.Collection("technicianPhones").Document(phone));
        }
        batch.CommitAsync().GetAwaiter().GetResult();
        return true;
    }

    // ---------------- customers ----------------

    public override (CustomerPublic? Customer, string? Error) RegisterCustomer(RegisterCustomerDto dto, string salt, string hash)
    {
        var phone = NormalizePhone(dto.Phone);
        var email = dto.Email.Trim();
        var id = "CUST-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var createdAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss");

        var custRef = _fs.Collection("customers").Document(id);
        var phoneRef = _fs.Collection("customerPhones").Document(phone);
        var emailRef = _fs.Collection("customerEmails").Document(Key(email));

        var data = new Dictionary<string, object>
        {
            ["name"] = dto.Name.Trim(),
            ["phone"] = phone,
            ["email"] = email,
            ["emailLower"] = email.ToLowerInvariant(),
            ["address"] = dto.Address.Trim(),
            ["city"] = dto.City.Trim(),
            ["pincode"] = dto.Pincode.Trim(),
            ["pwSalt"] = salt,
            ["pwHash"] = hash,
            ["createdAt"] = createdAt
        };

        // Phone and email must each belong to one account; the small lock documents enforce that
        var conflict = _fs.RunTransactionAsync<string>(async tx =>
        {
            var phoneSnap = await tx.GetSnapshotAsync(phoneRef);
            var emailSnap = await tx.GetSnapshotAsync(emailRef);
            if (phoneSnap.Exists) return "This phone number is already registered. Please sign in instead.";
            if (emailSnap.Exists) return "This email address is already registered. Please sign in instead.";

            tx.Create(custRef, data);
            tx.Set(phoneRef, new Dictionary<string, object> { ["id"] = id });
            tx.Set(emailRef, new Dictionary<string, object> { ["id"] = id });
            return string.Empty;
        }).GetAwaiter().GetResult();

        if (!string.IsNullOrEmpty(conflict)) return (null, conflict);

        return (new CustomerPublic(id, dto.Name.Trim(), phone, email, dto.Address.Trim(), dto.City.Trim(), dto.Pincode.Trim(), createdAt), null);
    }

    public override CustomerAuthRow? GetCustomerAuthByIdentifier(string identifier)
    {
        var text = (identifier ?? string.Empty).Trim();
        Query query = text.Contains('@')
            ? _fs.Collection("customers").WhereEqualTo("emailLower", text.ToLowerInvariant())
            : _fs.Collection("customers").WhereEqualTo("phone", NormalizePhone(text));

        var snap = query.Limit(1).GetSnapshotAsync().GetAwaiter().GetResult();
        return snap.Documents.Count > 0 ? ToCustomer(snap.Documents[0]) : null;
    }

    public override CustomerAuthRow? GetCustomerAuthById(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/')) return null;
        var snap = _fs.Collection("customers").Document(id).GetSnapshotAsync().GetAwaiter().GetResult();
        return snap.Exists ? ToCustomer(snap) : null;
    }

    public override (CustomerPublic? Customer, string? Error) UpdateCustomer(string id, UpdateCustomerDto dto)
    {
        var phone = NormalizePhone(dto.Phone);
        var email = dto.Email.Trim();
        var custRef = _fs.Collection("customers").Document(id);
        var newPhoneRef = _fs.Collection("customerPhones").Document(phone);
        var newEmailRef = _fs.Collection("customerEmails").Document(Key(email));

        var outcome = _fs.RunTransactionAsync<string>(async tx =>
        {
            var current = await tx.GetSnapshotAsync(custRef);
            if (!current.Exists) return "missing";

            var phoneSnap = await tx.GetSnapshotAsync(newPhoneRef);
            var emailSnap = await tx.GetSnapshotAsync(newEmailRef);
            if (phoneSnap.Exists && Str(phoneSnap, "id") != id)
                return "This phone number is already registered. Please use a different one.";
            if (emailSnap.Exists && Str(emailSnap, "id") != id)
                return "This email address is already registered. Please use a different one.";

            var oldPhone = Str(current, "phone");
            var oldEmail = Str(current, "email");
            if (oldPhone != phone && !string.IsNullOrEmpty(oldPhone))
                tx.Delete(_fs.Collection("customerPhones").Document(oldPhone));
            if (Key(oldEmail) != Key(email) && !string.IsNullOrEmpty(oldEmail))
                tx.Delete(_fs.Collection("customerEmails").Document(Key(oldEmail)));

            tx.Set(newPhoneRef, new Dictionary<string, object> { ["id"] = id });
            tx.Set(newEmailRef, new Dictionary<string, object> { ["id"] = id });
            tx.Update(custRef, new Dictionary<string, object>
            {
                ["name"] = dto.Name.Trim(),
                ["phone"] = phone,
                ["email"] = email,
                ["emailLower"] = email.ToLowerInvariant(),
                ["address"] = dto.Address.Trim(),
                ["city"] = dto.City.Trim(),
                ["pincode"] = dto.Pincode.Trim()
            });
            return string.Empty;
        }).GetAwaiter().GetResult();

        if (outcome == "missing") return (null, null);
        if (!string.IsNullOrEmpty(outcome)) return (null, outcome);
        return (GetCustomerAuthById(id)?.Profile, null);
    }

    public override List<RepairRequestRecord> GetCustomerRequests(string customerId)
    {
        var snap = _fs.Collection("requests")
            .WhereEqualTo("customerId", customerId)
            .GetSnapshotAsync().GetAwaiter().GetResult();

        return snap.Documents
            .Select(ToRequest)
            .OrderByDescending(r => r.SubmittedAt, StringComparer.Ordinal)
            .ThenByDescending(r => r.Id, StringComparer.Ordinal)
            .ToList();
    }
}

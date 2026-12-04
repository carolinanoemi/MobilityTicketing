using System.Security.Cryptography;

namespace MobilityTicketing.Reports.Application;

public sealed class ReportWorkflow(
    IReportObjectStore storage, IReportCatalogue catalogue, IUploadReceipts receipts, ExportLocation destination)
{
    private readonly IReportObjectStore _storage = storage;
    private readonly IReportCatalogue _catalogue = catalogue;
    private readonly IUploadReceipts _receipts = receipts;
    private readonly ExportLocation _destination = destination;

    public async Task<string> StageAsync(string reportId, byte[] bytes)
    {
        // Compute SHA-256 and count newline characters
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var rowCount = bytes.Count(b => b == (byte)'\n');

        // Reserve the receipt (refuses if already reserved)
        _receipts.Reserve(reportId);

        // Upload to object store
        var versionId = await _storage.UploadAsync(_destination, bytes);

        // Reject blank/null/None version IDs
        if (string.IsNullOrWhiteSpace(versionId) || versionId is "null" or "None")
            throw new InvalidOperationException(
                $"Upload returned invalid version ID '{versionId}' for report {reportId}.");

        // Write the receipt with all measurements
        var input = new ReportInput(reportId, _destination.Bucket, _destination.Key, versionId, sha256, rowCount);
        await _receipts.WriteAsync(input);

        return versionId;
    }

    public async Task<string> PublishAsync(string reportId, byte[] bytes, string? supersedes)
    {
        await StageAsync(reportId, bytes);
        return await RecoverAsync(reportId, supersedes);
    }

    public async Task<string> RecoverAsync(string reportId, string? supersedes)
    {
        // Read the staged receipt
        var input = await _receipts.ReadAsync(reportId);

        // Verify the uploaded version matches expectations
        var result = await CheckAsync(input);
        if (result != Verification.Matches)
            throw new InvalidOperationException(
                $"Verification failed for report {reportId}: {result}");

        // Commit to catalogue
        await _catalogue.SaveAsync(input, supersedes);

        return $"Saved {reportId}";
    }

    public async Task<Verification> VerifyAsync(string reportId)
    {
        ReportInput? report;
        try
        {
            report = await _catalogue.FindAsync(reportId);
        }
        catch (CatalogueException)
        {
            return Verification.CatalogueReadFailed;
        }

        if (report is null)
            return Verification.UnknownReport;

        return await CheckAsync(report);
    }

    private async Task<Verification> CheckAsync(ReportInput input)
    {
        byte[] bytes;
        try
        {
            bytes = await _storage.ReadVersionAsync(
                new ExportLocation(input.Bucket, input.Key), input.VersionId);
        }
        catch (ObjectStoreException)
        {
            return Verification.ReadFailed;
        }

        // Compute actual measurements
        var actualSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var actualRowCount = bytes.Count(b => b == (byte)'\n');

        // Compare with expected
        if (actualSha256 == input.Sha256 && actualRowCount == input.RowCount)
            return Verification.Matches;

        return Verification.Mismatch;
    }
}

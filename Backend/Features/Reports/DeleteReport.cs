using System.Security.Claims;
using Backend.Domain.Enums;
using Backend.Features.Projects;
using Backend.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Reports;

// Command: deletes one stored report, its row and its PDF. Owners and editors only, like generating one.
public static class DeleteReport
{
    public static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Handle(
        Guid id, Guid runId, Guid reportId, ClaimsPrincipal principal, ApplicationDbContext db, ReportStorage storage,
        CancellationToken cancellationToken)
    {
        var role = await ProjectAccess.RoleAsync(db, id, principal, cancellationToken);
        if (role is null)
            return TypedResults.NotFound();
        if (role == ProjectRole.Viewer)
            return TypedResults.Forbid();

        var reports = db.Reports.Where(report => report.Id == reportId && report.TestRunId == runId && report.TestRun.ProjectId == id);
        var storageKey = await reports.Select(report => report.StorageKey).SingleOrDefaultAsync(cancellationToken);
        // The row first, then the file: a row never points at a missing file. A second delete at the same moment finds no row.
        if (storageKey is null || await reports.ExecuteDeleteAsync(cancellationToken) == 0)
            return TypedResults.NotFound();

        storage.TryDelete(storage.PathFor(storageKey));
        return TypedResults.NoContent();
    }
}

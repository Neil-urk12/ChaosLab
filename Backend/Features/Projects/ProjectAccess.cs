using System.Security.Claims;
using Backend.Domain.Enums;
using Backend.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Features.Projects;

public static class ProjectAccess
{
    // The caller's role on an active project, or null when they are not an active member (callers answer 404).
    // A disabled account keeps its memberships but gets null too: its cookie stays valid for up to a minute, and in that
    // time it must not read the simulator token that disabling replaced. Its bearer token stops at once (Program.cs).
    public static Task<ProjectRole?> RoleAsync(
        ApplicationDbContext db, Guid projectId, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
        // UserRules.IsDisabled, in a form the query can translate.
        var disabledAfter = DateTimeOffset.UtcNow.AddYears(1);
        return db.ProjectMembers.AsNoTracking()
            .Where(member => member.ProjectId == projectId && member.UserId == userId
                && member.RemovedAt == null && member.Project.ArchivedAt == null
                && !member.User.IsDeleted && (member.User.LockoutEnd == null || member.User.LockoutEnd <= disabledAfter))
            .Select(member => (ProjectRole?)member.Role)
            .SingleOrDefaultAsync(cancellationToken);
    }
}

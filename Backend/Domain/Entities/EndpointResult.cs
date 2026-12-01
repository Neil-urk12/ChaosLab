
using System.Text.Json;

namespace Backend.Domain.Entities;

public class EndpointResult
{
    // Keys
    public Guid Id { get; set; }
    public Guid TestRunId { get; set; }
    public Guid EndpointId { get; set; }

    // Table properties
    public decimal OverallScore { get; set; }
    // The endpoint's category scores (Scorer.CategoryScore list); PROJECT.md decision "Endpoint score columns".
    public JsonDocument Evidence { get; set; } = null!;

    // Metadata
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    // Navigation properties
    public TestRun TestRun { get; set; } = null!;
    public ApiEndpoint Endpoint { get; set; } = null!;
}

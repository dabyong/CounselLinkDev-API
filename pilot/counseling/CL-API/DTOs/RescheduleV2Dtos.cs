using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CounselLink.API.DTOs;

// Existing login/session supplies the student ID, counselor app supplies EMP0001.
// In the synthetic-data deployment these are application-supplied IDs, NOT verified identities.
public sealed class RescheduleV2ProposalDto
{
    [Required]
    [RegularExpression("^(Student|Counselor)$", ErrorMessage = "ActorRole must be Student or Counselor.")]
    public string ActorRole { get; set; } = string.Empty;

    [Required, StringLength(7, MinimumLength = 1)]
    public string ActorID { get; set; } = string.Empty;

    [Required]
    public string? NewStart { get; set; }

    [Required]
    public string? NewEnd { get; set; }

    [Required, MinLength(1)]
    public string RescheduleNote { get; set; } = string.Empty;

    [JsonRequired]
    public int? ExpectedPendingProposalId { get; set; }
}

public sealed class RescheduleV2DecisionDto
{
    [Required]
    [RegularExpression("^(Student|Counselor)$", ErrorMessage = "ActorRole must be Student or Counselor.")]
    public string ActorRole { get; set; } = string.Empty;

    [Required, StringLength(7, MinimumLength = 1)]
    public string ActorID { get; set; } = string.Empty;
    [Range(1, int.MaxValue)]
    public int ProposalId { get; set; }
}

public sealed class RescheduleV2PendingDto
{
    public int RescheduleHistoryID { get; set; }
    public int AppointmentID { get; set; }
    public string Origin { get; set; } = string.Empty;
    public string ProposalStatus { get; set; } = string.Empty;
    public DateTime? OriginalStartDateTime { get; set; }
    public DateTime? OriginalEndDateTime { get; set; }
    public DateTime ProposedStartDateTime { get; set; }
    public DateTime ProposedEndDateTime { get; set; }
    public DateTime ExpiresAt => ProposedStartDateTime;
    public string? RescheduleNote { get; set; }
    public DateTime ProposedAt { get; set; }
}

using System;
using ExamMaker.Domain.Users;

namespace ExamMaker.Domain.Questions
{
    // Content snapshot taken each time a question revision is approved (context section 4.2, C1).
    // Other users keep reading the latest approved revision while the author edits or re-submits.
    public class QuestionApprovedRevision
    {
        public Guid QuestionId { get; set; }
        public Question? Question { get; set; }

        public int Revision { get; set; }

        // Catalog values at approval time; deliberately without foreign keys because the live question may be reclassified.
        public Guid SubjectId { get; set; }
        public Guid TopicId { get; set; }
        public int Grade { get; set; }

        public string Type { get; set; } = string.Empty;
        public string Difficulty { get; set; } = string.Empty;
        public string Stem { get; set; } = string.Empty;

        // jsonb, same shape as Question.Payload.
        public string Payload { get; set; } = "{}";

        public string? Explanation { get; set; }

        public Guid ApprovedBy { get; set; }
        public User? Approver { get; set; }

        public DateTime ApprovedAt { get; set; }
    }
}

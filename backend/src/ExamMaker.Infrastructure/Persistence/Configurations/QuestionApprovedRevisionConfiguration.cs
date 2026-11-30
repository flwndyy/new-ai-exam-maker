using ExamMaker.Domain.Questions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamMaker.Infrastructure.Persistence.Configurations
{
    internal sealed class QuestionApprovedRevisionConfiguration
        : IEntityTypeConfiguration<QuestionApprovedRevision>
    {
        public void Configure(EntityTypeBuilder<QuestionApprovedRevision> builder)
        {
            builder.ToTable("question_approved_revisions", table =>
            {
                table.HasCheckConstraint("ck_question_approved_revisions_revision", "revision >= 1");
                table.HasCheckConstraint("ck_question_approved_revisions_grade", "grade IN (10, 11, 12)");
                table.HasCheckConstraint(
                    "ck_question_approved_revisions_type",
                    "type IN ('MultipleChoice', 'TrueFalse', 'ShortAnswer', 'Essay')");
                table.HasCheckConstraint(
                    "ck_question_approved_revisions_difficulty",
                    "difficulty IN ('Recognition', 'Understanding', 'Application', 'HighApplication')");
            });

            builder.HasKey(x => new { x.QuestionId, x.Revision })
                .HasName("pk_question_approved_revisions");

            builder.Property(x => x.QuestionId).HasColumnName("question_id");
            builder.Property(x => x.Revision).HasColumnName("revision");
            builder.Property(x => x.SubjectId).HasColumnName("subject_id");
            builder.Property(x => x.TopicId).HasColumnName("topic_id");
            builder.Property(x => x.Grade).HasColumnName("grade");

            builder.Property(x => x.Type).HasColumnName("type").IsRequired();
            builder.Property(x => x.Difficulty).HasColumnName("difficulty").IsRequired();
            builder.Property(x => x.Stem).HasColumnName("stem").IsRequired();

            builder.Property(x => x.Payload)
                .HasColumnName("payload")
                .HasColumnType("jsonb")
                .IsRequired();

            builder.Property(x => x.Explanation).HasColumnName("explanation");
            builder.Property(x => x.ApprovedBy).HasColumnName("approved_by");

            builder.Property(x => x.ApprovedAt)
                .HasColumnName("approved_at")
                .HasColumnType("timestamp with time zone");

            builder.HasOne(x => x.Question)
                .WithMany()
                .HasForeignKey(x => x.QuestionId)
                .HasConstraintName("fk_question_approved_revisions_questions")
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(x => x.Approver)
                .WithMany()
                .HasForeignKey(x => x.ApprovedBy)
                .HasConstraintName("fk_question_approved_revisions_approver")
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasIndex(x => x.ApprovedBy)
                .HasDatabaseName("ix_question_approved_revisions_approved_by");
        }
    }
}

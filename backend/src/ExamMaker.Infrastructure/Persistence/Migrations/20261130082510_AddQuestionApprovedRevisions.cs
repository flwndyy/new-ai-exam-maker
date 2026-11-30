using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamMaker.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionApprovedRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "question_approved_revisions",
                columns: table => new
                {
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    topic_id = table.Column<Guid>(type: "uuid", nullable: false),
                    grade = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    difficulty = table.Column<string>(type: "text", nullable: false),
                    stem = table.Column<string>(type: "text", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    explanation = table.Column<string>(type: "text", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_question_approved_revisions", x => new { x.question_id, x.revision });
                    table.CheckConstraint("ck_question_approved_revisions_difficulty", "difficulty IN ('Recognition', 'Understanding', 'Application', 'HighApplication')");
                    table.CheckConstraint("ck_question_approved_revisions_grade", "grade IN (10, 11, 12)");
                    table.CheckConstraint("ck_question_approved_revisions_revision", "revision >= 1");
                    table.CheckConstraint("ck_question_approved_revisions_type", "type IN ('MultipleChoice', 'TrueFalse', 'ShortAnswer', 'Essay')");
                    table.ForeignKey(
                        name: "fk_question_approved_revisions_approver",
                        column: x => x.approved_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_question_approved_revisions_questions",
                        column: x => x.question_id,
                        principalTable: "questions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_question_approved_revisions_approved_by",
                table: "question_approved_revisions",
                column: "approved_by");

            // Backfill: a question that is Approved now has exactly one known approved revision, its current content.
            // Rows without a recorded reviewer are skipped; they stay readable as Approved through the live row.
            migrationBuilder.Sql("""
                INSERT INTO question_approved_revisions
                    (question_id, revision, subject_id, topic_id, grade, type, difficulty, stem, payload, explanation, approved_by, approved_at)
                SELECT id, revision, subject_id, topic_id, grade, type, difficulty, stem, payload, explanation,
                       reviewed_by, COALESCE(reviewed_at, updated_at)
                FROM questions
                WHERE status = 'Approved' AND reviewed_by IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "question_approved_revisions");
        }
    }
}

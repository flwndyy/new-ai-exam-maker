using System.Text.Json;
using ExamMaker.Application.Authentication;
using ExamMaker.Application.Questions;
using ExamMaker.Domain.Auditing;
using ExamMaker.Domain.Questions;
using ExamMaker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ExamMaker.Infrastructure.Questions;

public sealed class QuestionManagement(ExamMakerDbContext database, ILogger<QuestionManagement> logger) : IQuestionManagement
{
    /// <summary>
    /// Apply visibility and bank filters in SQL before paging; never expose another author's private draft.
    /// Questions that others are editing or reviewing after an approval appear once, as their latest approved revision.
    /// </summary>
    public async Task<QuestionPage> ListAsync(Guid actorId, QuestionQuery query, CancellationToken cancellationToken)
    {
        var actor = await ActorAsync(actorId, cancellationToken);
        ValidateQuery(query);
        var sharesApproved = actor.Role == Roles.Admin || actor.Role is Roles.Teacher or Roles.Head;
        var admin = actor.Role == Roles.Admin;
        var rows = database.Questions.AsNoTracking()
            .Select(x => new
            {
                Question = x,
                Snapshot = database.QuestionApprovedRevisions.Where(h => h.QuestionId == x.Id).OrderByDescending(h => h.Revision).FirstOrDefault()
            })
            .Select(r => new
            {
                r.Question,
                r.Snapshot,
                // Mirrors QuestionRules.ModeFor: only non-authors who share approved content swap in the snapshot.
                UseSnapshot = r.Snapshot != null && r.Question.CreatedBy != actor.Id && sharesApproved
                    && (admin || r.Question.DepartmentId == actor.DepartmentId)
                    && (r.Question.Status == "Draft" || r.Question.Status == "Submitted" || r.Question.Status == "Rejected")
            })
            .Where(r => r.UseSnapshot || admin || r.Question.CreatedBy == actor.Id
                || r.Question.DepartmentId == actor.DepartmentId && r.Question.Status == "Approved")
            .Where(r => !query.Mine || r.Question.CreatedBy == actor.Id)
            .Where(r => query.AiJobId == null || r.Question.AiJobId == query.AiJobId)
            .Where(r => query.Status == null || (r.UseSnapshot ? "Approved" : r.Question.Status) == query.Status)
            .Where(r => query.SubjectId == null || (r.UseSnapshot ? r.Snapshot!.SubjectId : r.Question.SubjectId) == query.SubjectId)
            .Where(r => query.TopicId == null || (r.UseSnapshot ? r.Snapshot!.TopicId : r.Question.TopicId) == query.TopicId)
            .Where(r => query.Grade == null || (r.UseSnapshot ? r.Snapshot!.Grade : r.Question.Grade) == query.Grade)
            .Where(r => query.Type == null || (r.UseSnapshot ? r.Snapshot!.Type : r.Question.Type) == query.Type)
            .Where(r => query.Difficulty == null || (r.UseSnapshot ? r.Snapshot!.Difficulty : r.Question.Difficulty) == query.Difficulty);
        var count = await rows.CountAsync(cancellationToken);
        var page = await rows.OrderByDescending(r => r.Question.CreatedAt).ThenBy(r => r.Question.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var names = await UserNamesAsync(page.SelectMany(r => new[] { (Guid?)r.Question.CreatedBy, r.Question.ReviewedBy,
            r.UseSnapshot ? r.Snapshot!.ApprovedBy : null }), cancellationToken);
        return new(query.Page, query.PageSize, count, (int)(((long)count + query.PageSize - 1) / query.PageSize),
            page.Select(r => r.UseSnapshot ? SnapshotView(r.Question, r.Snapshot!, names) : View(r.Question, names)).ToArray());
    }

    /// <summary>Return submitted work for eligible reviewers, excluding their own questions and other departments.</summary>
    public async Task<QuestionPage> ReviewQueueAsync(Guid actorId, QuestionReviewQuery query, CancellationToken cancellationToken)
    {
        var actor = await ActorAsync(actorId, cancellationToken);
        if (actor.Role is not (Roles.Head or Roles.Admin)) throw QuestionRules.Forbidden();
        ValidateQuery(new(query.Page, query.PageSize, SubjectId: query.SubjectId, TopicId: query.TopicId));
        var source = database.Questions.AsNoTracking().Where(x => x.Status == "Submitted" && x.CreatedBy != actor.Id
            && (actor.Role == Roles.Admin || x.DepartmentId == actor.DepartmentId)
            && (query.SubjectId == null || x.SubjectId == query.SubjectId) && (query.TopicId == null || x.TopicId == query.TopicId));
        return await PageAsync(source.OrderBy(x => x.SubmittedAt).ThenBy(x => x.Id), query.Page, query.PageSize, cancellationToken);
    }

    /// <summary>
    /// Hide inaccessible question identifiers behind the same 404 used for missing records. Non-authors receive the
    /// latest approved revision unless <paramref name="currentOnly"/> asks for the live row (review screens).
    /// </summary>
    public async Task<QuestionView> GetAsync(Guid actorId, Guid id, CancellationToken cancellationToken, bool currentOnly = false)
    {
        var actor = await ActorAsync(actorId, cancellationToken);
        var question = await ReadSource().SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw Missing();
        var snapshot = currentOnly ? null : await database.QuestionApprovedRevisions.AsNoTracking().Include(x => x.Approver)
            .Where(x => x.QuestionId == id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);
        return QuestionRules.ModeFor(actor, question, snapshot is not null, currentOnly) switch
        {
            QuestionRules.ReadMode.Current => View(question),
            QuestionRules.ReadMode.ApprovedSnapshot => SnapshotView(question, snapshot!,
                new Dictionary<Guid, string> { [question.CreatedBy] = question.Creator!.FullName, [snapshot!.ApprovedBy] = snapshot.Approver!.FullName }),
            _ => throw Missing()
        };
    }

    /// <summary>Create a manual draft with catalog-derived department and immutable author/provenance fields.</summary>
    public async Task<QuestionView> CreateAsync(Guid actorId, QuestionInput input, CancellationToken cancellationToken)
    {
        return (await MutateAsync(actorId, async actor =>
        {
            if (actor.Role is not (Roles.Teacher or Roles.Head)) throw QuestionRules.Forbidden();
            input = QuestionRules.Validate(input);
            var department = await CatalogAsync(input, cancellationToken);
            if (actor.DepartmentId != department) throw QuestionRules.Forbidden();
            var now = DateTime.UtcNow;
            var question = new Question
            {
                Id = Guid.NewGuid(),
                SubjectId = input.SubjectId!.Value,
                TopicId = input.TopicId!.Value,
                DepartmentId = department,
                Grade = input.Grade!.Value,
                Type = input.Type,
                Difficulty = input.Difficulty,
                Stem = input.Stem,
                Payload = input.Payload.GetRawText(),
                Explanation = input.Explanation,
                CreatedBy = actor.Id,
                CreatedAt = now,
                UpdatedAt = now
            };
            database.Questions.Add(question);
            Audit(actor.Id, question, "CreateQuestion", null, "Manual question; revision=1");
            return question;
        }, false, cancellationToken))!;
    }

    /// <summary>Lock the source row, preserve its department and apply pure revision/edit rules in one audited transaction.</summary>
    public async Task<QuestionView> UpdateAsync(Guid actorId, Guid id, QuestionInput input, CancellationToken cancellationToken)
    {
        return (await MutateAsync(actorId, async actor =>
        {
            var question = await LockQuestionAsync(actor, id, cancellationToken);
            QuestionRules.RequireOwner(actor, question);
            QuestionRules.RequireEditable(question);
            input = QuestionRules.Validate(input);
            if (await CatalogAsync(input, cancellationToken) != question.DepartmentId) throw QuestionRules.Invalid("subjectId");
            var classificationChanged = question.SubjectId != input.SubjectId || question.TopicId != input.TopicId || question.Grade != input.Grade;
            if (classificationChanged || question.Status == "Approved" && QuestionRules.HasContentChanges(question, input))
                await EnsureSourceChangeAllowedAsync(id, cancellationToken);
            var before = question.Status;
            var revision = question.Revision;
            if (QuestionRules.Edit(actor, question, input, DateTime.UtcNow))
                Audit(actor.Id, question, "UpdateQuestion", before, $"revision={revision}->{question.Revision}");
            return question;
        }, false, cancellationToken))!;
    }

    /// <summary>Serialize competing review decisions and let Application enforce the workflow and self-review rules.</summary>
    public async Task<QuestionView> TransitionAsync(Guid actorId, Guid id, QuestionAction action, string? note, CancellationToken cancellationToken,
        DateTimeOffset? expectedSubmittedAt = null) =>
        (await MutateAsync(actorId, async actor =>
        {
            var question = await LockQuestionAsync(actor, id, cancellationToken);
            var before = question.Status;
            if (action is QuestionAction.Approve or QuestionAction.Reject)
            {
                QuestionRules.RequireReviewer(actor, question);
                if (expectedSubmittedAt is null) throw QuestionRules.Invalid("submittedAt");
                // Legacy rows may contain microseconds; compare the same UTC millisecond visible to JavaScript Date.
                if (question.SubmittedAt is not DateTime submittedAt
                    || submittedAt.Ticks / TimeSpan.TicksPerMillisecond != expectedSubmittedAt.Value.UtcDateTime.Ticks / TimeSpan.TicksPerMillisecond)
                    throw new QuestionException(409, "Conflict", "Lượt gửi duyệt đã thay đổi. Hãy tải lại và đọc nội dung trước khi duyệt.");
            }
            if (action == QuestionAction.Archive)
            {
                // Preserve the same permission/state error precedence before inspecting exam membership.
                QuestionRules.RequireArchive(actor, question);
                await EnsureSourceChangeAllowedAsync(id, cancellationToken);
            }
            if (QuestionRules.Transition(actor, question, action, note, DateTime.UtcNow))
            {
                Audit(actor.Id, question, action + "Question", before,
                    action is QuestionAction.Approve or QuestionAction.Reject ? question.ReviewNote : null);
                // Same transaction as the status change, so an approved revision is never visible without its history row.
                if (action == QuestionAction.Approve) database.QuestionApprovedRevisions.Add(QuestionRules.SnapshotApproved(question, actor.Id));
            }
            return question;
        }, false, cancellationToken))!;

    /// <summary>Delete an owned editable question without exam references, unlinking collection membership in the same transaction.</summary>
    public async Task DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken)
    {
        await MutateAsync(actorId, async actor =>
        {
            var question = await LockQuestionAsync(actor, id, cancellationToken);
            QuestionRules.RequireOwner(actor, question);
            if (question.Status is not ("Draft" or "Rejected")) throw QuestionRules.InvalidState();
            if (await database.ExamVersionQuestions.AnyAsync(x => x.SourceQuestionId == id, cancellationToken)) throw Referenced();
            // Collection ownership does not prevent the author deleting an eligible bank question (context section 8.1).
            // RETURNING identifies only memberships actually removed, even if a collection is edited concurrently.
            var affectedSets = await database.Database.SqlQuery<Guid>($"""
                DELETE FROM question_set_items WHERE question_id = {id}
                RETURNING question_set_id AS "Value"
                """).ToListAsync(cancellationToken);
            foreach (var setId in affectedSets.Distinct())
                database.AuditLogs.Add(AuditLog.Create(
                    actor.Id,
                    "QuestionSet",
                    setId,
                    question.DepartmentId,
                    "RemoveQuestionFromSet",
                    note: $"Source question deleted; question={id}; revision={question.Revision}"));
            Audit(actor.Id, question, "DeleteQuestion", question.Status,
                $"revision={question.Revision}; subject={question.SubjectId}; topic={question.TopicId}; removedCollectionLinks={affectedSets.Count}");
            // Approved history belongs to the question (a reopened Draft/Rejected one keeps its earlier revisions); drop it first (FK RESTRICT).
            await database.QuestionApprovedRevisions.Where(x => x.QuestionId == id).ExecuteDeleteAsync(cancellationToken);
            // Execute the restricted delete in PostgreSQL; tracked collection links must not trigger client-side cascades.
            await database.Questions.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken);
            return null;
        }, true, cancellationToken);
    }

    /// <summary>Protect live actor permissions and catalog data while committing question changes and audits atomically.</summary>
    private async Task<QuestionView?> MutateAsync(Guid actorId, Func<AuthenticatedUser, Task<Question?>> operation,
        bool deleting, CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            await database.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", cancellationToken);
            // Lock only this actor; unrelated A4 provisioning must not stall every question writer.
            var actor = await ActorAsync(actorId, cancellationToken, lockForMutation: true);
            await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(48683402)", cancellationToken);
            var question = await operation(actor);
            await database.SaveChangesAsync(cancellationToken);
            var result = question is null ? null : View(await ReadSource().SingleAsync(x => x.Id == question.Id, cancellationToken));
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception exception) when (exception is PostgresException || exception is DbUpdateException { InnerException: PostgresException })
        {
            var postgres = (exception as PostgresException ?? exception.InnerException as PostgresException)!;
            logger.LogWarning("Question mutation failed: {Type}; SQLSTATE {Code}; stack {Stack}", exception.GetType().Name, postgres.SqlState, exception.StackTrace);
            if (deleting && postgres.SqlState == PostgresErrorCodes.ForeignKeyViolation) throw Referenced();
            if (postgres.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected
                or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.UniqueViolation)
                throw new QuestionException(409, "Conflict", "Dữ liệu đang được sử dụng hoặc thay đổi. Hãy tải lại trước khi thử lại.");
            throw new QuestionException(500, "InternalError", "Không thể lưu câu hỏi. Hãy kiểm tra dữ liệu trước khi thử lại.");
        }
    }

    /// <summary>Reject invisible identifiers before any row lock, then lock, refresh and recheck visibility for concurrent state changes.</summary>
    private async Task<Question> LockQuestionAsync(AuthenticatedUser actor, Guid id, CancellationToken cancellationToken)
    {
        var visible = await database.Questions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (visible is null || !QuestionRules.CanRead(actor, visible)) throw Missing();
        var question = await database.Questions.FromSqlInterpolated($"SELECT * FROM questions WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken) ?? throw Missing();
        await database.Entry(question).ReloadAsync(cancellationToken);
        if (!QuestionRules.CanRead(actor, question)) throw Missing();
        return question;
    }

    /// <summary>Protect sources used by editable or submitted exams before reopening, reclassifying or archiving them.</summary>
    private async Task EnsureSourceChangeAllowedAsync(Guid id, CancellationToken cancellationToken)
    {
        // Lock all referencing versions, including frozen ones that could be withdrawn into an editable state.
        // A competing submit locks the version before its source questions; a deadlock is safely retried as Conflict.
        var versions = await database.ExamVersions.FromSqlInterpolated($"""
            SELECT v.* FROM exam_versions v
            WHERE EXISTS (SELECT 1 FROM exam_version_questions i
                WHERE i.exam_version_id = v.id AND i.source_question_id = {id})
            ORDER BY v.id FOR SHARE OF v
            """).AsNoTracking().Include(x => x.Exam).ThenInclude(x => x!.Creator).ToListAsync(cancellationToken);
        var blocking = versions.Where(x => x.Status is "Draft" or "Rejected" or "Submitted").OrderBy(x => x.Id).ToArray();
        if (blocking.Length > 0)
            throw new QuestionException(409, "QuestionReferenced", "Không thể sửa câu đang được đề tham chiếu; hãy liên hệ người tạo đề để gỡ liên kết.",
                references: new(blocking.Length, blocking.Take(20).Select(x => new QuestionExamReference(x.ExamId, x.Id, x.Status,
                    new QuestionUser(x.Exam!.CreatedBy, x.Exam.Creator!.FullName))).ToArray()));
    }

    /// <summary>Validate topic/subject/grade together and derive the immutable department from trusted catalog data.</summary>
    private async Task<Guid> CatalogAsync(QuestionInput input, CancellationToken cancellationToken) =>
        await database.Topics.Where(x => x.Id == input.TopicId && x.SubjectId == input.SubjectId && x.Grade == input.Grade)
            .Select(x => (Guid?)x.Subject!.DepartmentId).SingleOrDefaultAsync(cancellationToken) ?? throw QuestionRules.Invalid("topicId");

    /// <summary>Read live role, activation and department instead of trusting cached token claims.</summary>
    private async Task<AuthenticatedUser> ActorAsync(Guid id, CancellationToken cancellationToken, bool lockForMutation = false)
    {
        // SHARE conflicts with role/activation updates, unlike KEY SHARE, and is held until the mutation commits.
        var users = lockForMutation
            ? database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id = {id} FOR SHARE")
            : database.Users;
        var user = await users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null || !user.IsActive)
            throw new QuestionException(401, "Unauthorized", "Chưa xác thực");
        if (user.Role is not (Roles.Teacher or Roles.Head or Roles.Admin)) throw QuestionRules.Forbidden();
        return new(user.Id, user.CognitoSub, user.Email, user.FullName, user.Role, user.DepartmentId, null, true);
    }

    /// <summary>Reject unsupported enum values, empty identifiers and unsafe pagination offsets before SQL execution.</summary>
    private static void ValidateQuery(QuestionQuery query)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 100 || (long)(query.Page - 1) * query.PageSize > int.MaxValue
            || query.Status != null && !QuestionRules.States.Contains(query.Status) || query.Grade is not (null or 10 or 11 or 12)
            || query.Type != null && !QuestionRules.Types.Contains(query.Type) || query.Difficulty != null && !QuestionRules.Difficulties.Contains(query.Difficulty)
            || query.SubjectId == Guid.Empty || query.TopicId == Guid.Empty || query.AiJobId == Guid.Empty) throw QuestionRules.Invalid("query");
    }

    /// <summary>Materialize only the requested page and project payload JSON plus public author/reviewer references.</summary>
    private static async Task<QuestionPage> PageAsync(IQueryable<Question> source, int page, int size, CancellationToken cancellationToken)
    {
        var count = await source.CountAsync(cancellationToken);
        var items = await source.Include(x => x.Creator).Include(x => x.Reviewer).Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new(page, size, count, (int)(((long)count + size - 1) / size), items.Select(View).ToArray());
    }

    private IQueryable<Question> ReadSource() => database.Questions.AsNoTracking().Include(x => x.Creator).Include(x => x.Reviewer);

    /// <summary>Return the OpenAPI Question shape, including a JSON object payload rather than an escaped JSON string.</summary>
    private static QuestionView View(Question q) => new(q.Id, q.SubjectId, q.TopicId, q.DepartmentId, q.Grade, q.Type, q.Difficulty,
        q.Stem, JsonSerializer.Deserialize<JsonElement>(q.Payload), q.Explanation, q.Status, q.Revision, q.Source, q.AiJobId, q.AiOrdinal,
        q.AiVerification, q.AiVerificationNote, q.AiReviewedByAuthor, new(q.CreatedBy, q.Creator!.FullName), q.SubmittedAt,
        q.ReviewedBy is Guid reviewer ? new(reviewer, q.Reviewer!.FullName) : null, q.ReviewedAt, q.ReviewNote, q.CreatedAt, q.UpdatedAt);

    /// <summary>Resolve display names for author/reviewer references in one query instead of per-row includes.</summary>
    private async Task<Dictionary<Guid, string>> UserNamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.OfType<Guid>().Distinct().ToArray();
        return await database.Users.AsNoTracking().Where(u => distinct.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
    }

    private static QuestionView View(Question q, IReadOnlyDictionary<Guid, string> names) => new(q.Id, q.SubjectId, q.TopicId, q.DepartmentId, q.Grade,
        q.Type, q.Difficulty, q.Stem, JsonSerializer.Deserialize<JsonElement>(q.Payload), q.Explanation, q.Status, q.Revision, q.Source, q.AiJobId,
        q.AiOrdinal, q.AiVerification, q.AiVerificationNote, q.AiReviewedByAuthor, new(q.CreatedBy, names[q.CreatedBy]), q.SubmittedAt,
        q.ReviewedBy is Guid reviewer ? new(reviewer, names[reviewer]) : null, q.ReviewedAt, q.ReviewNote, q.CreatedAt, q.UpdatedAt);

    /// <summary>
    /// Present the latest approved revision of a question that is being edited or reviewed again. Workflow fields of the pending
    /// round (submission, notes, AI flags) are withheld; approval implies the author review an AI question needs.
    /// </summary>
    private static QuestionView SnapshotView(Question q, QuestionApprovedRevision s, IReadOnlyDictionary<Guid, string> names) => new(q.Id,
        s.SubjectId, s.TopicId, q.DepartmentId, s.Grade, s.Type, s.Difficulty, s.Stem, JsonSerializer.Deserialize<JsonElement>(s.Payload),
        s.Explanation, "Approved", s.Revision, q.Source, q.AiJobId, q.AiOrdinal, "NotChecked", null, q.Source == "AI",
        new(q.CreatedBy, names[q.CreatedBy]), null, new(s.ApprovedBy, names[s.ApprovedBy]), s.ApprovedAt, null, q.CreatedAt, s.ApprovedAt,
        PendingRevision: q.Revision);

    /// <summary>Persist workflow history in the same transaction, including deletes without a polymorphic foreign key.</summary>
    private void Audit(Guid actorId, Question question, string action, string? from, string? note) =>
        database.AuditLogs.Add(AuditLog.Create(
            actorId,
            "Question",
            question.Id,
            question.DepartmentId,
            action,
            from,
            action == "DeleteQuestion" ? null : question.Status,
            note));

    private static QuestionException Missing() => new(404, "NotFound", "Không tìm thấy câu hỏi.");
    private static QuestionException Referenced() => new(409, "QuestionReferenced", "Câu hỏi đang được đề tham chiếu.");
}

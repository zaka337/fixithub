using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using FixItHub.Application.Models;

namespace FixItHub.Application.Assistant;

public interface IGroundingRetriever
{
    Task<GroundingContext> RetrieveAsync(CurrentUser user, string question, CancellationToken cancellationToken = default);
}

/// <summary>
/// Retrieval step of the RAG flow (keyword retrieval over EF Core data, no embeddings).
/// 1. The question is split into keywords. 2. Requests are searched ONLY inside the user's scope (the repository applies the role rule:
/// resident = own, technician = assigned, coordinator = all). 3. A request identifier typed in the question is checked with the same
/// access rule; a request the user may not see never enters the context. 4. Work notes of the chosen requests, matching service
/// categories and the knowledge base are added. 5. The context is bounded (items and characters) and every item has a source id.
/// </summary>
public sealed partial class GroundingRetriever(
    IRequestQueries queries,
    ITechnicianRepository technicians,
    IServiceCategoryRepository categories,
    IKnowledgeRepository knowledge,
    AssistantOptions options) : IGroundingRetriever
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "are", "was", "what", "when", "where", "who", "how", "why", "does", "did", "can", "could", "would", "should",
        "this", "that", "with", "from", "have", "has", "had", "you", "your", "about", "please", "tell", "show", "give", "any", "all", "not",
        "there", "their", "them", "then", "than", "been", "will", "its", "our", "out", "off", "get", "got",
    };

    // Words that mean "talk about my requests in general".
    private static readonly HashSet<string> GeneralWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "request", "requests", "status", "progress", "update", "updates", "work", "job", "jobs", "assigned", "summary", "summarize",
        "summarise", "open", "pending", "completed", "done", "recorded", "notes", "technician", "latest", "recent",
    };

    public async Task<GroundingContext> RetrieveAsync(CurrentUser user, string question, CancellationToken cancellationToken = default)
    {
        var keywords = Tokenize(question);
        var wantsGeneral = keywords.Overlaps(GeneralWords);

        Guid? technicianId = null;
        if (user.IsTechnician)
        {
            technicianId = (await technicians.GetByUserIdAsync(user.UserId, cancellationToken))?.Id;
        }

        var scope = new RequestScope(user.Role, user.UserId, technicianId);
        var denied = new List<string>();
        var chosen = new List<Guid>();

        // An identifier typed by the user gets the SAME access check as opening the request.
        foreach (Match match in GuidPattern().Matches(question))
        {
            var id = Guid.Parse(match.Value);
            var access = await queries.GetAccessInfoAsync(id, cancellationToken);
            if (access is not null && RequestAccessRules.CanView(user, access))
            {
                chosen.Add(id);
            }
            else
            {
                denied.Add(match.Value); // unknown and forbidden look the same: nothing is revealed
            }
        }

        var summaries = await queries.SearchAsync(scope, new RequestQuery(), cancellationToken);
        // "Status / progress / summary" words only widen the search when nothing in the question names a specific request.
        var specific = summaries.Any(s => Score(s, keywords, false) > 0);
        foreach (var summary in summaries
                     .Select(s => (Summary: s, Score: Score(s, keywords, wantsGeneral && !specific)))
                     .Where(x => x.Score > 0 && !chosen.Contains(x.Summary.Id))
                     .OrderByDescending(x => x.Score).ThenByDescending(x => x.Summary.CreatedAtUtc)
                     .Take(options.MaxRequestsInContext))
        {
            chosen.Add(summary.Summary.Id);
        }

        var items = new List<(SourceRefDto Source, string Text)>();
        var extras = new List<(SourceRefDto Source, string Text)>(); // categories and guidance keep a reserved share of the budget
        foreach (var id in chosen.Distinct().Take(options.MaxRequestsInContext))
        {
            var detail = await queries.GetDetailAsync(id, cancellationToken);
            if (detail is null)
            {
                continue;
            }

            items.Add((new SourceRefDto($"REQ:{id}", "request", detail.Title, id), DescribeRequest(detail)));
            foreach (var note in detail.WorkUpdates.OrderByDescending(w => w.CreatedAtUtc).Take(3).OrderBy(w => w.CreatedAtUtc))
            {
                var text = $"Work note by {note.AuthorName} on {note.CreatedAtUtc:yyyy-MM-dd} ({note.MinutesSpent} min) for request \"{detail.Title}\": {note.Note}";
                items.Add((new SourceRefDto($"NOTE:{id}/{note.Id}", "work note", $"Work note on {detail.Title}", id), text));
            }
        }

        foreach (var category in (await categories.ListAsync(true, cancellationToken))
                     .Where(c => keywords.Overlaps(Tokenize(c.Name + " " + c.Description))).Take(2))
        {
            extras.Add((new SourceRefDto($"CAT:{category.Id}", "category", category.Name, null), $"Service category {category.Name}: {category.Description}"));
        }

        foreach (var entry in (await knowledge.ListAsync(cancellationToken))
                     .Select(e => (Entry: e, Score: keywords.Intersect(Tokenize(e.Title + " " + e.Keywords + " " + e.Body)).Count()))
                     .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Take(3))
        {
            extras.Add((new SourceRefDto($"KB:{entry.Entry.Code}", "knowledge", entry.Entry.Title, null), $"{entry.Entry.Title}: {entry.Entry.Body}"));
        }

        return new GroundingContext(Bound(items, extras), denied);
    }

    // Item and total size limits keep the prompt small and the cost predictable. The extras (categories, guidance) are measured first so
    // that a long list of requests can never push all of them out; the request items then use the remaining budget.
    private List<ContextItem> Bound(List<(SourceRefDto Source, string Text)> items, List<(SourceRefDto Source, string Text)> extras)
    {
        string Clip(string text) => text.Length > options.MaxItemCharacters ? text[..options.MaxItemCharacters] + "..." : text;

        var keptExtras = new List<(SourceRefDto Source, string Text)>();
        var reserved = 0;
        foreach (var (source, text) in extras)
        {
            var clipped = Clip(text);
            if (reserved + clipped.Length > options.MaxContextCharacters / 2)
            {
                break;
            }

            reserved += clipped.Length;
            keptExtras.Add((source, clipped));
        }

        var result = new List<ContextItem>();
        var total = 0;
        foreach (var (source, text) in items)
        {
            var clipped = Clip(text);
            if (total + clipped.Length > options.MaxContextCharacters - reserved)
            {
                break;
            }

            total += clipped.Length;
            result.Add(new ContextItem("S" + (result.Count + 1).ToString(CultureInfo.InvariantCulture), source, clipped));
        }

        foreach (var (source, text) in keptExtras)
        {
            result.Add(new ContextItem("S" + (result.Count + 1).ToString(CultureInfo.InvariantCulture), source, text));
        }

        return result;
    }

    private static int Score(RequestSummaryDto request, HashSet<string> keywords, bool wantsGeneral)
    {
        var words = Tokenize($"{request.Title} {request.Location} {request.CategoryName} {request.Status} {request.Priority} {request.TechnicianName}");
        var score = keywords.Intersect(words).Count() * 3;
        return score + (wantsGeneral ? 1 : 0);
    }

    private static string DescribeRequest(RequestDetailDto d)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Request \"{d.Title}\" (id {d.Id}) at {d.Location}. Category: {d.CategoryName}. Priority: {d.Priority}. Status: {d.Status}. ");
        text.Append(CultureInfo.InvariantCulture, $"Resident: {d.ResidentName}. Technician: {d.TechnicianName ?? "not assigned yet"}. Created {d.CreatedAtUtc:yyyy-MM-dd}.");
        if (d.AssignedAtUtc is { } assigned) { text.Append(CultureInfo.InvariantCulture, $" Assigned {assigned:yyyy-MM-dd}."); }
        if (d.StartedAtUtc is { } started) { text.Append(CultureInfo.InvariantCulture, $" Started {started:yyyy-MM-dd}."); }
        if (d.CompletedAtUtc is { } completed) { text.Append(CultureInfo.InvariantCulture, $" Completed {completed:yyyy-MM-dd}."); }
        text.Append(CultureInfo.InvariantCulture, $" Description: {d.Description}");
        if (!string.IsNullOrWhiteSpace(d.CompletionSummary)) { text.Append(CultureInfo.InvariantCulture, $" Completion summary: {d.CompletionSummary}"); }
        text.Append(CultureInfo.InvariantCulture, $" Total recorded work: {d.TotalMinutes} minutes.");
        return text.ToString();
    }

    internal static HashSet<string> Tokenize(string text) =>
        [.. WordPattern().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length >= 3 && !Stopwords.Contains(w))];

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"[a-z0-9]+")]
    private static partial Regex WordPattern();
}

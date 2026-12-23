using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace DiscoveryToScope.Core
{
    public sealed class SowLine
    {
        public string Phase { get; set; } = "";
        public string Role { get; set; } = "";
        public string Size { get; set; } = "";
        public decimal? Hours { get; set; }
        public string? Assumptions { get; set; }
        public string ReviewStatus { get; set; } = Choices.Draft;
    }

    public sealed class SowRequirement
    {
        public string? Key { get; set; }
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public string? Priority { get; set; }
        public string? Fit { get; set; }
        public string? Rationale { get; set; }
        public string ReviewStatus { get; set; } = Choices.Draft;
        public List<SowLine> Lines { get; } = new List<SowLine>();
    }

    /// <summary>Everything the statement of work prints, read from the scope document and its session.</summary>
    public sealed class SowDocument
    {
        public string Organization { get; set; } = "";
        public string Engagement { get; set; } = "";
        public string Status { get; set; } = Choices.Draft;
        public int Version { get; set; } = 1;
        public string? ClientQuestion { get; set; }
        public DateTime? GeneratedOn { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovedOn { get; set; }
        public string? CurrentState { get; set; }
        public string? SuccessMeasures { get; set; }
        public List<SowRequirement> Requirements { get; } = new List<SowRequirement>();
    }

    /// <summary>
    /// Renders a scope document as a draft statement of work (HTML). It opens with the client's
    /// question, then scope, what is not in this scope, phases and estimate, assumptions, and how
    /// the two teams work together.
    ///
    /// Only approved requirements and approved estimate lines appear. A Claude proposal that no
    /// person approved never reaches the document, whatever the caller passes in.
    /// </summary>
    public sealed class SowRenderer
    {
        public static readonly string[] StandardAssumptions =
        {
            "Work happens in your Power Platform environment and your Azure subscription. Your team has access to every table, flow, app and line of code, and all of the data, from the first day.",
            "Your team names one decision maker for each phase and reviews each phase before the next one begins.",
            "Hours are estimates for planning. If what we learn in Discover and Design changes the scope, we revise this document together before work continues.",
            "Rates are applied in the commercial proposal, not in this document.",
        };

        private readonly SowDocument doc;
        private readonly List<SowRequirement> inScope;
        private readonly List<SowRequirement> outOfScope;

        public SowRenderer(SowDocument doc)
        {
            this.doc = doc;
            var approved = doc.Requirements
                .Where(requirement => requirement.ReviewStatus == Choices.Approved)
                .OrderBy(requirement => KeyNumber(requirement.Key))
                .ThenBy(requirement => requirement.Title, StringComparer.Ordinal)
                .ToList();
            var ordered = Choices.Priority.Labels
                .SelectMany(priority => approved.Where(requirement => requirement.Priority == priority))
                .Concat(approved.Where(requirement => !Choices.Priority.Contains(requirement.Priority)))
                .ToList();
            inScope = ordered.Where(requirement => requirement.Fit != Choices.OutOfScope).ToList();
            outOfScope = ordered.Where(requirement => requirement.Fit == Choices.OutOfScope).ToList();
        }

        public decimal TotalHours() => ApprovedLines().Sum(pair => pair.Line.Hours ?? 0m);

        public string Render(bool includeApproval = true)
        {
            var approved = doc.Status == Choices.Approved;
            var question = string.IsNullOrWhiteSpace(doc.ClientQuestion) ? "(not captured)" : doc.ClientQuestion!;
            var title = approved ? "Statement of work" : "Draft statement of work";
            var html = new List<string>
            {
                "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"/><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/><title>" + Esc(title) + "</title>",
                "<style>" + Styles + "</style></head><body>",
            };
            if (!approved)
            {
                html.Add("<p class=\"banner\">Draft for review. Not yet approved.</p>");
            }
            html.Add("<p class=\"eyebrow\">" + Esc(title) + " &middot; Version " + doc.Version.ToString(CultureInfo.InvariantCulture) + "</p>");
            html.Add("<h1>" + Esc(doc.Organization) + "</h1>");
            html.Add("<p class=\"meta\">" + Esc(doc.Engagement) + "</p>");

            html.Add("<h2>The question</h2>");
            html.Add("<p>The engagement starts with a question:</p>");
            html.Add("<blockquote>" + Esc(question) + "</blockquote>");
            html.Add("<p>This document is the plan for answering it.</p>");

            AppendParagraphSection(html, "Where you are today", doc.CurrentState);
            AppendParagraphSection(html, "What success looks like", doc.SuccessMeasures);
            AppendScope(html);
            AppendOutOfScope(html);
            AppendPhases(html);
            AppendAssumptions(html);

            html.Add("<h2>How we work together</h2>");
            html.Add("<p>We build with your team, inside your environment, one phase at a time. Your staff see the work as it takes shape, " +
                "test it against how they really work, and decide what moves forward. You own everything from day one. " +
                "We stay in the work as it grows, and each process builds on the last.</p>");

            if (includeApproval)
            {
                AppendApproval(html, approved);
            }
            html.Add("</body></html>");
            return string.Join("\n", html);
        }

        private void AppendApproval(List<string> html, bool approved)
        {
            html.Add("<h2>Approval</h2>");
            if (approved && doc.ApprovedOn != null)
            {
                html.Add("<p>Approved by " + Esc(doc.ApprovedByName) + " on " + Esc(FormatDate(doc.ApprovedOn.Value)) + ".</p>");
            }
            else
            {
                html.Add("<p>Awaiting approval. Status: " + Esc(doc.Status) + ".</p>");
            }
            html.Add("<p class=\"footnote\">Every requirement and estimate line in this document was approved by a person. " +
                "Proposals that were not approved do not appear." +
                (doc.GeneratedOn == null ? "" : " Generated " + Esc(FormatDate(doc.GeneratedOn.Value)) + ".") + "</p>");
        }

        private IEnumerable<ApprovedLine> ApprovedLines() =>
            inScope.SelectMany(requirement => requirement.Lines
                .Where(line => line.ReviewStatus == Choices.Approved)
                .Select(line => new ApprovedLine(requirement, line)));

        private sealed class ApprovedLine
        {
            public ApprovedLine(SowRequirement requirement, SowLine line)
            {
                Requirement = requirement;
                Line = line;
            }

            public SowRequirement Requirement { get; }

            public SowLine Line { get; }
        }

        private void AppendScope(List<string> html)
        {
            html.Add("<h2>Scope</h2>");
            if (inScope.Count == 0)
            {
                html.Add("<p>No requirements are approved yet.</p>");
                return;
            }
            html.Add("<table><tr><th>Requirement</th><th>Priority</th><th>Fit</th></tr>");
            foreach (var requirement in inScope)
            {
                html.Add("<tr><td><strong>" + Esc(Label(requirement)) + "</strong><br/>" + Esc(requirement.Description) +
                    "</td><td>" + Esc(requirement.Priority) + "</td><td>" + Esc(requirement.Fit) + "</td></tr>");
            }
            html.Add("</table>");
            html.Add("<p class=\"footnote\">Standard: works as shipped. Configure: setup with no code (tables, forms, views, flows). Build: custom code or an integration.</p>");
        }

        private void AppendOutOfScope(List<string> html)
        {
            if (outOfScope.Count == 0)
            {
                return;
            }
            html.Add("<h2>Not in this scope</h2>");
            html.Add("<p>These came up in discovery and matter. They belong somewhere else, or in a later phase:</p><ul>");
            foreach (var requirement in outOfScope)
            {
                html.Add("<li><strong>" + Esc(Label(requirement)) + ".</strong> " + Esc(requirement.Rationale) + "</li>");
            }
            html.Add("</ul>");
        }

        private void AppendPhases(List<string> html)
        {
            html.Add("<h2>Phases and estimate</h2>");
            var lines = ApprovedLines().ToList();
            if (lines.Count == 0)
            {
                html.Add("<p>No estimate lines are approved yet.</p>");
                return;
            }
            var phaseNumber = 0;
            foreach (var phase in Choices.Phase.Labels)
            {
                var inPhase = lines.Where(pair => pair.Line.Phase == phase).ToList();
                if (inPhase.Count == 0)
                {
                    continue;
                }
                phaseNumber++;
                html.Add("<h3>Phase " + phaseNumber.ToString(CultureInfo.InvariantCulture) + ": " + Esc(phase) + "</h3>");
                html.Add("<table><tr><th>Requirement</th><th>Role</th><th>Size</th><th class=\"num\">Hours</th></tr>");
                foreach (var pair in inPhase)
                {
                    html.Add("<tr><td>" + Esc(Label(pair.Requirement)) + "</td><td>" + Esc(pair.Line.Role) + "</td><td>" + Esc(pair.Line.Size) +
                        "</td><td class=\"num\">" + FormatHours(pair.Line.Hours ?? 0m) + "</td></tr>");
                }
                html.Add("<tr class=\"total\"><td colspan=\"3\">Phase total</td><td class=\"num\">" +
                    FormatHours(inPhase.Sum(pair => pair.Line.Hours ?? 0m)) + "</td></tr></table>");
            }
            html.Add("<h3>Hours by role</h3><table><tr><th>Role</th><th class=\"num\">Hours</th></tr>");
            foreach (var role in Choices.Role.Labels)
            {
                var forRole = lines.Where(pair => pair.Line.Role == role).ToList();
                if (forRole.Count > 0)
                {
                    html.Add("<tr><td>" + Esc(role) + "</td><td class=\"num\">" + FormatHours(forRole.Sum(pair => pair.Line.Hours ?? 0m)) + "</td></tr>");
                }
            }
            html.Add("<tr class=\"total\"><td>Total estimate</td><td class=\"num\">" + FormatHours(TotalHours()) + "</td></tr></table>");
        }

        private void AppendAssumptions(List<string> html)
        {
            html.Add("<h2>Assumptions</h2><ul>");
            foreach (var assumption in StandardAssumptions)
            {
                html.Add("<li>" + Esc(assumption) + "</li>");
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in ApprovedLines())
            {
                if (!string.IsNullOrWhiteSpace(pair.Line.Assumptions) && seen.Add(pair.Line.Assumptions!))
                {
                    html.Add("<li>" + Esc(pair.Line.Assumptions) + "</li>");
                }
            }
            html.Add("</ul>");
        }

        private static void AppendParagraphSection(List<string> html, string heading, string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return;
            }
            html.Add("<h2>" + Esc(heading) + "</h2>");
            html.Add("<p>" + Esc(body).Replace("\n", "<br/>") + "</p>");
        }

        /// <summary>Keys are R1, R2 ... R15: sort by the number, not the text, so R10 follows R9.</summary>
        public static int KeyNumber(string? key)
        {
            var digits = key == null ? "" : Regex.Replace(key, "[^0-9]", "");
            if (digits.Length == 0)
            {
                return 100000;
            }
            return int.Parse(digits.Length > 5 ? digits.Substring(0, 5) : digits, CultureInfo.InvariantCulture);
        }

        private static string Label(SowRequirement requirement) =>
            string.IsNullOrWhiteSpace(requirement.Key) ? requirement.Title : requirement.Key + ". " + requirement.Title;

        private static string FormatHours(decimal hours) =>
            Math.Round(hours, 0, MidpointRounding.AwayFromZero).ToString("#,0", CultureInfo.InvariantCulture);

        private static string FormatDate(DateTime value) => value.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);

        private static string Esc(string? value) => value == null ? "" : WebUtility.HtmlEncode(value);

        private const string Styles =
            "body{font-family:Helvetica,Arial,sans-serif;color:#33475B;background:#FAF8F4;font-size:11pt;line-height:1.45;margin:32px auto;max-width:860px;padding:0 16px;}" +
            "h1{color:#16304A;font-size:22pt;margin:4px 0;}h2{color:#16304A;font-size:14pt;border-bottom:2px solid #22C0B2;padding-bottom:3px;margin-top:22px;}" +
            "h3{color:#16304A;font-size:11.5pt;margin:14px 0 4px;}.eyebrow{text-transform:uppercase;letter-spacing:1px;font-size:8.5pt;color:#0D7A72;margin:0;}" +
            ".meta{color:#636466;margin-top:0;}blockquote{font-size:13pt;font-style:italic;color:#16304A;border-left:4px solid #22C0B2;margin:8px 0;padding:4px 14px;}" +
            "table{width:100%;border-collapse:collapse;margin:6px 0;}th{background:#F2EEE7;text-align:left;padding:5px 6px;font-size:9.5pt;}" +
            "td{border-bottom:1px solid #E2DED6;padding:5px 6px;vertical-align:top;font-size:9.5pt;}.num{text-align:right;}" +
            ".total td{font-weight:bold;border-top:2px solid #16304A;}.banner{background:#F2EEE7;border:1px solid #E2DED6;padding:6px 10px;font-size:9pt;}" +
            ".footnote{font-size:8.5pt;color:#636466;}";
    }
}

using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private const string DiscussionsUrl = "https://github.com/rusty-win-tools/Hub/discussions/";
    private sealed record Idea(string Id, int Number, string Title, int UpvoteCount, bool ViewerCanUpvote, bool ViewerHasUpvoted, bool Closed);

    private static HyperlinkButton DiscussionLink(string text, string path) =>
        new() { Content = text, NavigateUri = new Uri(DiscussionsUrl + path) };

    private static async Task<JsonElement> DiscussionQueryAsync(string query, object variables)
    {
        var start = new ProcessStartInfo("gh.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "api", "graphql", "--hostname", "github.com", "--input", "-" }
        };
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        const string unavailable = "Hub couldn’t complete the GitHub request. Check your GitHub CLI sign-in or open Ideas in the browser.";
        try
        {
            using var process = Process.Start(start) ?? throw new IOException(unavailable);
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { query, variables }));
            process.StandardInput.Close();
            await process.WaitForExitAsync();
            await error;
            var result = await output;
            if (process.ExitCode != 0) throw new InvalidOperationException(unavailable);
            var reply = JsonSerializer.Deserialize<JsonElement>(result);
            if (reply.TryGetProperty("errors", out _) || !reply.TryGetProperty("data", out var data))
                throw new InvalidOperationException(unavailable);
            return data;
        }
        catch (Exception e) when (e is IOException or JsonException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(unavailable, e);
        }
    }

    private static async Task<(string User, string Repository, string Category)> IdeasAccountAsync()
    {
        var result = await DiscussionQueryAsync("""
            query { viewer { login } repository(owner:"rusty-win-tools", name:"Hub") { id discussionCategory(slug:"ideas") { id } } }
            """, new { });
        var repo = result.GetProperty("repository");
        if (repo.ValueKind != JsonValueKind.Object || repo.GetProperty("discussionCategory").ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The Ideas category isn’t available.");
        return (result.GetProperty("viewer").GetProperty("login").ToString(), repo.GetProperty("id").ToString(),
            repo.GetProperty("discussionCategory").GetProperty("id").ToString());
    }

    private async Task RequestFeatureAsync()
    {
        var title = new TextBox { Header = "Title", MaxLength = 150, PlaceholderText = "What would make Hub better?" };
        var body = new TextBox { Header = "Details", AcceptsReturn = true, MinHeight = 110, MaxHeight = 210,
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, MaxLength = 4000 };
        var draft = Stack(title, body, Hint("Public GitHub discussion. Review your account and text before posting. Only the title and details are submitted."),
            DiscussionLink("Use GitHub in the browser instead", "new?category=ideas"));
        if (!await AskAsync("Request a feature", draft, "Review account & post", validate: () =>
            string.IsNullOrWhiteSpace(title.Text) || string.IsNullOrWhiteSpace(body.Text) ? "Add a title and details first." : null)) return;
        await ExclusiveAsync(async () =>
        {
            try
            {
                var account = await IdeasAccountAsync();
                var review = Stack(Note($"Post publicly as @{account.User} in rusty-win-tools/Hub · Ideas"), Heading(title.Text), Note(body.Text));
                if (!await AskAsync("Publish this feature request?", review, "Post on GitHub", preferCancel: true)) return;
                var posted = await DiscussionQueryAsync("""
                    mutation($repo:ID!, $category:ID!, $title:String!, $body:String!) {
                      createDiscussion(input:{repositoryId:$repo, categoryId:$category, title:$title, body:$body}) { discussion { number } }
                    }
                    """, new { repo = account.Repository, category = account.Category, title = title.Text.Trim(), body = body.Text.Trim() });
                int number = posted.GetProperty("createDiscussion").GetProperty("discussion").GetProperty("number").GetInt32();
                await AskAsync("Feature request posted", DiscussionLink($"View discussion #{number}", number.ToString()), "Done", "");
            }
            catch (InvalidOperationException e)
            {
                var copy = Note(title.Text + "\n\n" + body.Text);
                copy.IsTextSelectionEnabled = true;
                await AskAsync("Check Ideas before retrying", Stack(Hint(e.Message), copy,
                    DiscussionLink("Open Ideas on GitHub", "categories/ideas")), "Done", "");
            }
        });
    }

    private Task VoteAsync() => ExclusiveAsync(async () =>
    {
        if (!await AskAsync("Community voting", Stack(
            Note("Load recent public Ideas and your votes with your GitHub CLI sign-in. No vote is made until you confirm."),
            DiscussionLink("Browse and vote in your browser", "categories/ideas")), "Load ideas")) return;
        var account = await IdeasAccountAsync();
        var data = await DiscussionQueryAsync("""
            query($category:ID!) { repository(owner:"rusty-win-tools",name:"Hub") {
              discussions(first:30,categoryId:$category,orderBy:{field:UPDATED_AT,direction:DESC}) {
                nodes { id number title upvoteCount viewerCanUpvote viewerHasUpvoted closed }
              }
            } }
            """, new { category = account.Category });
        var ideas = data.GetProperty("repository").GetProperty("discussions").GetProperty("nodes")
            .Deserialize<Idea[]>(JsonSerializerOptions.Web) ?? [];
        var list = Stack(Hint($"Signed in as @{account.User} · Recent ideas by vote count"),
            DiscussionLink("All ideas on GitHub", "categories/ideas"));
        if (ideas.Length == 0) list.Children.Add(Hint("No ideas yet. Use Request a feature to start the conversation."));
        ContentDialog? dialog = null;
        Idea? selected = null;
        foreach (var idea in ideas.OrderByDescending(i => i.UpvoteCount))
        {
            var actions = RustyUi.Toolbar(DiscussionLink($"Read #{idea.Number}", idea.Number.ToString()));
            if (!idea.Closed && (idea.ViewerCanUpvote || idea.ViewerHasUpvoted))
                actions.Children.Add(Jump(idea.ViewerHasUpvoted ? "Remove vote…" : "Upvote…", () => { selected = idea; dialog?.Hide(); }));
            list.Children.Add(Card(Stack(Note(idea.Title), Hint($"{idea.UpvoteCount} votes"), actions)));
        }
        await AskAsync("Hub ideas", list, "Done", "", configure: prompt => dialog = prompt);
        if (selected is not { } item) return;
        string action = item.ViewerHasUpvoted ? "Remove vote" : "Upvote";
        if (!await ConfirmAsync($"{action} as @{account.User}?", $"rusty-win-tools/Hub #{item.Number}\n{item.Title}",
            action, preferCancel: true)) return;
        await DiscussionQueryAsync(item.ViewerHasUpvoted
            ? "mutation($id:ID!){removeUpvote(input:{subjectId:$id}){subject{id}}}"
            : "mutation($id:ID!){addUpvote(input:{subjectId:$id}){subject{id}}}", new { id = item.Id });
        Notify($"Updated your vote on #{item.Number}.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
    });
}

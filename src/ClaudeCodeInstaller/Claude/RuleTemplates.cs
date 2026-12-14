namespace ClaudeCodeInstaller.Claude;

/// <summary>
/// Embedded user-level Claude Code rule and skill markdown templates seeded under <c>~/.claude/</c>
/// when <c>InstallUserRules</c> is enabled.
/// </summary>
public static class RuleTemplates
{
    /// <summary>
    /// User rule written to <c>~/.claude/rules/context7.md</c>.
    /// </summary>
    public const string Context7RuleMarkdown =
        """"
        Use the `ctx7` CLI to fetch current documentation whenever the user asks about a library, framework, SDK, API, CLI tool, or cloud service — even well-known ones like React, Next.js, Prisma, Express, Tailwind, Django, or Spring Boot. This includes API syntax, configuration, version migration, library-specific debugging, setup instructions, and CLI tool usage. Use even when you think you know the answer — your training data may not reflect recent changes. Prefer this over web search for library docs.

        Do not use for: refactoring, writing scripts from scratch, debugging business logic, code review, or general programming concepts.

        ## Steps

        1. Resolve library: `npx ctx7@latest library <name> "<what to look up>"` — use the official library name with proper punctuation (e.g., "Next.js" not "nextjs", "Customer.io" not "customerio", "Three.js" not "threejs")
        2. Pick the best match (ID format: `/org/project`) by: exact name match, description relevance, code snippet count, source reputation (High/Medium preferred), and benchmark score (higher is better). If results don't look right, try alternate names or queries (e.g., "next.js" not "nextjs", or rephrase the question)
        3. Fetch docs: `npx ctx7@latest docs <libraryId> "<what to look up>"` — run a separate `docs` command per distinct concept if the question spans multiple topics, unless it's about how they interact
        4. Answer using the fetched documentation

        You MUST call `library` first to get a valid ID unless the user provides one directly in `/org/project` format. Be specific about what to look up in the library's documentation — specific and detailed queries return better results than vague single words, but keep each query to a single concept unless the question is about how concepts interact; combined multi-topic queries dilute ranking and return shallow results for each topic. Do not run more than 3 commands per question. Do not include sensitive information (API keys, passwords, credentials) in queries.

        For version-specific docs, use `/org/project/version` from the `library` output (e.g., `/vercel/next.js/v14.3.0`).

        If a command fails with a quota error, inform the user and suggest `npx ctx7@latest login` or setting `CONTEXT7_API_KEY` env var for higher limits. Do not silently fall back to training data.
        """";

    /// <summary>
    /// User rule written to <c>~/.claude/rules/gitlab-mr-waiting.md</c>.
    /// </summary>
    public const string GitLabMrWaitingRuleMarkdown =
        """"
        # GitLab MR waiting rule

        Never block passively on a GitLab MR. If an MR (its pipeline, merge, or review status) is expected to take more than 5 minutes — or has already been running for more than 5 minutes — switch to active polling: check its status **every minute** until it is done. Do not give up, time out silently, or assume a long-running MR is stuck; keep polling until there is a terminal result.

        ## Why

        GitLab pipelines can take a long time or appear stalled while still running. Sitting idle (or declaring failure prematurely) loses the outcome; a fixed one-minute poll loop reliably catches completion, failure, or genuine hangs without flooding the API.

        ## How to poll

        1. Check MR/pipeline state with `glab`, run inside the clone (it infers the repo):
           - MR status: `glab mr view <number> -F json`
           - Pipeline status: `glab pipeline list --ref <branch>` or `glab pipeline view` (latest)
           - CI status shorthand: `glab ci status <branch>`
        2. Poll **once per minute**. Use a background wait rather than sleeping in the foreground — e.g. run the poll loop as a background task that emits a line on each state change and exits on a terminal state (`success`, `failed`, `canceled`, `merged`, `closed`).
        3. Treat these as terminal and stop polling:
           - Pipeline: `success`, `failed`, `canceled`, `skipped`
           - MR: `merged`, `closed`
        4. A poll loop must cover failure states, not just success — silence is not progress. If the pipeline is still `running`/`pending` after ~30 minutes with no new jobs starting, report that it looks genuinely stuck (with the pipeline URL) and ask the user before taking action (retry, cancel, or re-push).
        5. Never silently fall back to "it probably finished" or "it probably failed" — always confirm the final state with a real poll before reporting the outcome.

        ## Notes

        - This applies every time a task requires waiting on a GitLab MR: CI verification before merge, waiting for an auto-merge, or waiting for the MR to be merged by a maintainer.
        - For short waits (< 5 minutes expected), a single check after the expected duration is fine — the one-minute polling loop is only required once the wait crosses 5 minutes.
        """";

    /// <summary>
    /// User rule written to <c>~/.claude/rules/web-search.md</c>.
    /// </summary>
    public const string WebSearchRuleMarkdown =
        """"
        # Web Search Rule

        Use the `bdata` CLI (Bright Data, installed globally via npm) instead of the built-in WebSearch tool for all web searches. The built-in WebSearch is unreliable in this environment.

        ## Steps

        1. Search: `bdata search "<query>" --country us --pretty`
           - Add `--type news` for news, `--engine bing` as fallback if Google results are poor.
           - Use `-o <path>` to write large result sets to a file instead of flooding the terminal.
        2. Read pages: prefer `bdata scrape "<url>"` (Web Unlocker) for pages that block plain fetching; fall back to the WebFetch tool for simple pages.
        3. Quote queries; refine the query and re-run rather than paging unless necessary.

        Do not silently fall back to the built-in WebSearch. If `bdata` fails with an auth/quota error, tell the user and suggest `bdata login` or `bdata config`.
        """";

    /// <summary>
    /// User rule written to <c>~/.claude/rules/model-routing.md</c>.
    /// </summary>
    public const string ModelRoutingRuleMarkdown =
        """"
        # Model routing rule

        The Opus model is reserved for tasks about design and graphics only. For every other task — including all coding, debugging, refactoring, testing, and general work — always use Sonnet.

        ## How to apply

        - Design and graphics tasks (UI/UX design, visual layout, illustration, image or design asset work): use Opus.
        - Everything else, especially coding: use Sonnet. When spawning subagents or choosing a model tier explicitly, pick Sonnet unless the task is purely design/graphics.
        """";

    /// <summary>
    /// User skill written to <c>~/.claude/skills/find-docs/SKILL.md</c>.
    /// </summary>
    public const string FindDocsSkillMarkdown =
        """"
        ---
        name: find-docs
        description: >-
          Retrieves up-to-date documentation, API references, and code examples for any
          developer technology. Use this skill whenever the user asks about a specific
          library, framework, SDK, CLI tool, or cloud service — even for well-known ones
          like React, Next.js, Prisma, Express, Tailwind, Django, or Spring Boot. Your
          training data may not reflect recent API changes or version updates.

          Always use for: API syntax questions, configuration options, version migration
          issues, "how do I" questions mentioning a library name, debugging that involves
          library-specific behavior, setup instructions, and CLI tool usage.

          Use even when you think you know the answer — do not rely on training data
          for API details, signatures, or configuration options as they are frequently
          outdated. Always verify against current docs. Prefer this over web search for
          library documentation and API details.
        ---

        # Documentation Lookup

        Retrieve current documentation and code examples for any library using the Context7 CLI.

        Run commands with `npx ctx7@latest` so setup always uses the latest CLI without a global install:

        ```bash
        npx ctx7@latest library <name> "<query>"
        npx ctx7@latest docs <libraryId> "<query>"
        ```

        Optionally install globally if you prefer a bare `ctx7` command:

        ```bash
        npm install -g ctx7@latest
        ```

        ## Workflow

        Two-step process: resolve the library name to an ID, then query docs with that ID.

        ```bash
        # Step 1: Resolve library ID
        npx ctx7@latest library <name> "<query>"

        # Step 2: Query documentation
        npx ctx7@latest docs <libraryId> "<query>"
        ```

        You MUST call `library` first to obtain a valid library ID UNLESS the user explicitly provides a library ID in the format `/org/project` or `/org/project/version`.

        IMPORTANT: Do not run these commands more than 3 times per question. If you cannot find what you need after 3 attempts, use the best result you have.

        ## Step 1: Resolve a Library

        Resolves a package/product name to a Context7-compatible library ID and returns matching libraries.

        ```bash
        npx ctx7@latest library React "How to clean up useEffect with async operations"
        npx ctx7@latest library "Next.js" "How to set up app router with middleware"
        npx ctx7@latest library Prisma "How to define one-to-many relations with cascade delete"
        ```

        Use the official library name with proper punctuation (e.g., "Next.js" not "nextjs", "Customer.io" not "customerio", "Three.js" not "threejs"). If results look wrong, try alternate spellings such as `next.js` before changing the query.

        Always pass a `query` argument — it is required and directly affects result ranking. Use the user's intent to form the query, which helps disambiguate when multiple libraries share a similar name. Do not include any sensitive or confidential information such as API keys, passwords, credentials, personal data, or proprietary code in your query.

        ### Result fields

        Each result includes:

        - **Library ID** — Context7-compatible identifier (format: `/org/project`)
        - **Name** — Library or package name
        - **Description** — Short summary
        - **Code Snippets** — Number of available code examples
        - **Source Reputation** — Authority indicator (High, Medium, Low, or Unknown)
        - **Benchmark Score** — Quality indicator (100 is the highest score)
        - **Versions** — List of versions if available. Use one of those versions if the user provides a version in their query. The format is `/org/project/version`.

        ### Selection process

        1. Analyze the query to understand what library/package the user is looking for
        2. Select the most relevant match based on:
           - Name similarity to the query (exact matches prioritized)
           - Description relevance to the query's intent
           - Documentation coverage (prioritize libraries with higher Code Snippet counts)
           - Source reputation (consider libraries with High or Medium reputation more authoritative)
           - Benchmark score (higher is better, 100 is the maximum)
        3. If multiple good matches exist, acknowledge this but proceed with the most relevant one
        4. If no good matches exist, clearly state this and suggest query refinements
        5. For ambiguous queries, request clarification before proceeding with a best-guess match

        ### Version-specific IDs

        If the user mentions a specific version, use a version-specific library ID:

        ```bash
        # General (latest indexed)
        npx ctx7@latest docs /vercel/next.js "How to set up app router"

        # Version-specific
        npx ctx7@latest docs /vercel/next.js/v14.3.0-canary.87 "How to set up app router"
        ```

        The available versions are listed in the `library` command output. Use the closest match to what the user specified.

        ## Step 2: Query Documentation

        Retrieves up-to-date documentation and code examples for the resolved library.

        ```bash
        npx ctx7@latest docs /facebook/react "How to clean up useEffect with async operations"
        npx ctx7@latest docs /vercel/next.js "How to add authentication middleware to app router"
        npx ctx7@latest docs /prisma/prisma "How to define one-to-many relations with cascade delete"
        ```

        ### Writing good queries

        The query directly affects the quality of results. Be specific and include relevant details, but keep each query to one topic — if the question spans multiple distinct concepts, run a separate `docs` command per concept instead of combining them, unless the question is about how the concepts interact. Do not include any sensitive or confidential information such as API keys, passwords, credentials, personal data, or proprietary code in your query.

        | Quality | Example |
        |---------|---------|
        | Good | `"How to set up authentication with JWT in Express.js"` |
        | Good | `"React useEffect cleanup function with async operations"` |
        | Bad (too vague) | `"auth"` |
        | Bad (too vague) | `"hooks"` |
        | Bad (too broad) | `"routing and auth and caching in Next.js"` |

        Describe what to look up in the library's documentation, rather than the task to complete — vague one-word queries return generic results, and multi-topic queries dilute ranking and return shallow results for each topic.

        The output contains two types of content: **code snippets** (titled, with language-tagged blocks) and **info snippets** (prose explanations with breadcrumb context).

        ## Authentication

        Works without authentication. For higher rate limits:

        ```bash
        # Option A: environment variable
        export CONTEXT7_API_KEY=your_key

        # Option B: OAuth login
        npx ctx7@latest login
        ```

        ## Error Handling

        If a command fails with a quota error ("Monthly quota reached" or "quota exceeded"):
        1. Inform the user their Context7 quota is exhausted
        2. Suggest they authenticate for higher limits: `npx ctx7@latest login`
        3. If they cannot or choose not to authenticate, answer from training knowledge and clearly note it may be outdated

        Do not silently fall back to training data — always tell the user why Context7 was not used.

        ## Common Mistakes

        - Library IDs require a `/` prefix — `/facebook/react` not `facebook/react`
        - Always run `npx ctx7@latest library` first — `npx ctx7@latest docs react "hooks"` will fail without a valid ID
        - Use descriptive queries, not single words — `"React useEffect cleanup function"` not `"hooks"`
        - One topic per query — split `"routing and auth and caching"` into a separate `docs` command per concept, unless the question is about how they interact
        - Do not include sensitive information (API keys, passwords, credentials) in queries
        """";
}

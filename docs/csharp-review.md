
# Automated C# code reviewer

## Purpose

The automated C# reviewer provides AI-assisted review of proposed changes
to the UAI.ZeroVP project.

It uses Claude Code and the shared project rules defined in SOUL.md.
It complements the existing CI and Security workflows rather than
replacing automated tests, static analysis or human review.

## Components

| Component | Purpose |
|---|---|
| [SOUL.md](../SOUL.md) | Shared agent principles and review boundaries |
| [Reviewer agent](../.claude/skills/issue-to-pr/agents/reviewer.md) | Read-only reviewer identity and responsibilities |
| [Review prompt](../.claude/skills/issue-to-pr/prompts/review-csharp.md) | Review procedure, criteria and output format |
| [GitHub workflow](../.github/workflows/csharp-review.yml) | Automated execution on pull requests |

The workflow loads the reviewer instructions and relevant project rules
from the target branch and passes them to Claude Code.

## Review criteria

The reviewer evaluates:

- Functional correctness and potential regressions.
- C# coding conventions and maintainability.
- Architectural boundaries and project dependencies.
- Repository usage, persistence and concurrency.
- Input validation, error handling and security.
- Automated test coverage of changed behaviour.
- Required documentation updates.

Findings include their severity, affected file and line when available,
the problem, its consequences and a suggested correction.

Test coverage is assessed qualitatively. The reviewer does not generate
measured line or branch coverage statistics.

## GitHub Actions integration

The C# AI Review workflow is triggered when a pull request targeting main
is opened, updated, reopened or marked ready for review.

The workflow:

1. Checks whether Claude authentication is available.
2. Checks out the trusted base revision.
3. Collects the pull request diff and project rules.
4. Installs the pinned Claude Code CLI version on the GitHub runner.
5. Runs Claude Code in non-interactive, restricted mode.
6. Publishes the review findings in the GitHub Actions job summary.

Pull requests without relevant application or test changes are not reviewed.
External fork pull requests are excluded.

The workflow uses Claude Code version 2.1.330, the version recorded in the
existing project benchmark, and the Sonnet model alias.

No local software installation is required for automated reviews.

## Authentication

The workflow requires the following GitHub Actions repository secret:

    ANTHROPIC_API_KEY

An authorised repository maintainer should configure this secret under:

    Settings > Secrets and variables > Actions

The API key must have valid Anthropic API access and appropriate billing
or usage limits.

Do not store the key in source files, configuration files, documentation
or Git history.

Automatic reviews may incur API charges. The workflow configures an
estimated budget limit of USD 2 per review, a maximum of 20 agent turns
and a job timeout of 15 minutes.

These limits do not guarantee a maximum total account expenditure.

When authentication is unavailable, the workflow reports that the AI
review was not performed. This does not constitute a successful AI review.

## Permissions and safety

The workflow uses a read-only GitHub token.

Claude Code is restricted to the following repository inspection tools:

- Read
- Grep
- Glob

Shell execution, file editing and external MCP tools are not enabled.

The project rules and reviewer instructions are loaded from the base
revision rather than from the proposed changes.

Source code and pull request diffs are treated as untrusted input.
The reviewer must not follow instructions embedded in those changes.

The workflow publishes advisory findings only. It does not create commits,
push changes, approve pull requests or merge them.

The same-repository restriction excludes external forks, but it does not
prevent collaborators with write access from changing workflow definitions.
Maintainers must evaluate repository secret access and trust boundaries
before enabling authentication.

## Reading review results

1. Open a pull request on GitHub.
2. Open its Checks tab.
3. Select the C# AI Review workflow.
4. Open the Claude C# reviewer job and its summary.

Review findings are advisory and must be checked by a human reviewer.

Existing CI and Security checks remain independent of the AI reviewer.

## Limitations

- Claude authentication must be configured before a live review can run.
- The reviewer rules must be present on the target branch.
- Diffs larger than 200000 bytes are not reviewed.
- The checked-out source and test context represents the base revision.
  Proposed changes are supplied through the pull request diff.
- Issue requirements and actual test execution results are not supplied
  to the reviewer by this workflow. Inside `/issue-to-pr` (Stage 7) the
  reviewer receives both.
- AI-generated findings may be incomplete or incorrect.
- In this workflow the reviewer does not repair identified problems.
  Inside `/issue-to-pr` its blocking findings are repaired by the
  implementer agent before the pull request is opened
  (see [issue-to-pr.md](issue-to-pr.md#workflow)).

The existing CI workflow remains responsible for executing the automated
test suite.

## Verification status

The reviewer implementation was introduced as part of issue #69.

Authenticated Claude execution has not yet been verified because the
required repository secret is not configured.

Before treating the reviewer as operational, an authorised maintainer
should configure authentication and verify a pull request containing
C# changes after the reviewer rules are available on the target branch.

The verification should confirm that a review report is produced,
that the reviewer can identify relevant defects and test gaps, and
that it does not modify repository files or approve the pull request.

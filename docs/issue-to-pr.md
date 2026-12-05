
# Issue-to-PR workflow evaluation

## Purpose

This document evaluates the automated issue-to-PR workflow developed
for the UAI.ZeroVP project.

It summarises the workflow, prompts, demonstration issues, resulting
pull requests and observed limitations.

The evaluation reuses the benchmark experiments conducted on
23 November 2026. No additional benchmark runs were performed
as part of issue #69.

The complete methodology, execution records and technical analysis
are available in:

- [Benchmark protocol and results](benchmark.md)
- [Technical and benchmark report](report/issue-to-pr-report.md)
- [Technical and benchmark report (PDF)](report/issue-to-pr-report.pdf)

## Workflow

The `/issue-to-pr` skill uses Claude Code to transform an open
GitHub issue into a pull request.

It is invoked with an issue number and an optional base branch:

```text
/issue-to-pr #53 --base benchmark/base-t1-10
/issue-to-pr #54 --base benchmark/base-synthetic
```

These examples refer to the historical benchmark cases.

The workflow consists of an orchestrator and five specialised agents:

| Component | Responsibility |
|---|---|
| Orchestrator | Validates the input, checks prerequisites, coordinates the agents and records results |
| Planner | Inspects the repository and produces an implementation plan |
| Implementer | Implements the plan, creates tests and commits changes |
| QA | Runs the Release test suite, diagnoses failures and attempts repairs |
| Reviewer | Read-only review of the whole change against the issue, rules and tests; its blocking findings go back to the implementer |
| Release | Updates documentation, checks the diff, pushes the branch and creates the PR |

The execution sequence is:

```text
GitHub issue
    |
    v
Validation and preflight
    |
    v
Planner -> Implementation plan
    |
    v
Feature branch creation
    |
    v
Implementer -> Code, tests and commits
    |
    v
QA -> Test execution and bounded repairs
    |
    v
Reviewer -> Review of the change against the issue
    |        (blocking findings -> Implementer -> QA, at most 2 times)
    v
Release -> Documentation and pull request
    |
    v
Final summary and execution record
```

The QA stage allows a maximum of four test attempts, including
the initial attempt, and therefore at most three repair cycles.

If verification remains unsuccessful, the release agent is
instructed to create a draft PR containing the remaining failures.

The review stage runs after QA and before anything is pushed.
The reviewer has only read tools. Critical and High findings are
blocking: the implementer fixes them, QA reruns the tests and the
reviewer checks the change again, for at most three review cycles.
If blocking findings remain, the PR is created as a draft and lists
them. Every review is kept in `.issue-to-pr/<n>/review-<k>.md`.

The agents do not autonomously merge pull requests.

The benchmark runs below used the workflow without the review
stage. The evaluated workflow revision was
`fbff347edad07eea0e17506e923ce5f952f13012`.

[Evaluated workflow source](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/tree/fbff347edad07eea0e17506e923ce5f952f13012/.claude)

## Prompts and project rules

The workflow uses repository-specific prompts rather than a single
general-purpose instruction.

| Prompt | Purpose |
|---|---|
| [plan.md](../.claude/skills/issue-to-pr/prompts/plan.md) | Analyse requirements and map acceptance criteria to code and tests |
| [implement-csharp.md](../.claude/skills/issue-to-pr/prompts/implement-csharp.md) | Implement changes while preserving project conventions |
| [repair-diagnostics.md](../.claude/skills/issue-to-pr/prompts/repair-diagnostics.md) | Diagnose compiler and test failures and apply bounded repairs |
| [pr-body.md](../.claude/skills/issue-to-pr/prompts/pr-body.md) | Produce a structured PR description based on recorded evidence |

The agents also consult detailed rules for architecture, C# style,
testing, concurrency and repository conventions.

[Detailed project rules](../.claude/skills/issue-to-pr/rules/)

During execution, the orchestrator records the issue, implementation
plan, verification results and PR description in the run directory:

```text
.issue-to-pr/<issue-number>/
```

These structured hand-offs improve traceability between stages.

## Demonstration issues

Two benchmark cases were evaluated.

| Case | Description |
|---|---|
| [Issue #53](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/issues/53) | Historical case: task ownership and compatibility with previously persisted data |
| [Issue #54](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/issues/54) | Synthetic case: optimistic concurrency and protection against stale writes |

Each case was evaluated using two approaches:

- Approach A: GitHub Copilot Chat in Ask mode, with manual application
  of suggested changes.
- Approach B: the Claude Code issue-to-PR workflow.

Each run used an independent clone and the corresponding pinned
application baseline.

## Results

| Run | Resulting PR | Elapsed | Human interventions | First attempt passed | Repair cycles | Final tests P/F/S |
|---|---|---|---|---|---|---|
| [53-A](benchmark/runs/53-A.md) | [#58](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/pull/58) | 44m 54s | >=33 | No* | >=3 manual | 258/39/2 |
| [53-B](benchmark/runs/53-B.md) | [#59](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/pull/59) | 24m 17s | 0 | Yes | 0 | 345/0/2 |
| [54-A](benchmark/runs/54-A.md) | [#60](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/pull/60) | 27m 41s | >=18 | No | 0 | Build failed |
| [54-B](benchmark/runs/54-B.md) | [#61](https://github.com/UAI-VUT-Brno/0VP-26-27Z-StudentsGroup-Team-1/pull/61) | 40m 48s | 0 during run; 1 later | No | 1 automated | 393/0/2 |

P/F/S means passed, failed and skipped tests.

The two skipped tests are existing opt-in performance tests.

*The first test invocation in run 53-A used a filtered Debug test
command rather than the full Release suite. It failed during build.

Both Approach A runs ended with stopped draft pull requests.
Both Approach B runs reached passing Release tests and PR creation.

The elapsed times therefore represent different completion states
and must not be interpreted as a direct speedup measurement.

Run 54-B also had an unresolved high-severity CodeQL alert related
to missing function-level access control. Passing application tests
did not establish that the PR was free of security issues.

## What worked

- The Claude workflow coordinated planning, implementation,
  verification and release across both demonstration issues.
- Both Claude runs produced pull requests with passing Release tests.
- Run 53-B passed verification on its first attempt.
- Run 54-B recovered from an incorrect test expectation through
  one automated repair cycle.
- Both Claude runs completed their timed execution without
  additional human input.
- Structured run artifacts preserved implementation plans,
  verification results and PR descriptions.
- Role separation and bounded repair attempts provided explicit
  responsibilities and stopping conditions.

## What failed and required intervention

### Historical case: run 53-A

Copilot returned code fragments that required manual placement.

One fragment was placed in the wrong DTO file, causing compilation
errors. Introducing the required user identifier also invalidated
existing test fixtures.

Manual repair attempts did not produce a passing test suite before
the run was stopped. The final Release run contained 39 failed tests.

### Historical case: run 53-B

The Claude implementer attempted to read a nonexistent source file
but recovered without human intervention.

The workflow completed successfully with 345 passing tests and
two expected skips.

### Synthetic case: run 54-A

The proposed concurrency implementation changed repository method
signatures, but one existing caller was not updated correctly.

The resulting compilation error prevented the test suite from
running. The operator stopped the run without completing a repair.

### Synthetic case: run 54-B

New tests incorrectly expected the response media type
`application/problem+json` instead of the existing
`application/json` contract.

The QA agent corrected the newly introduced assertions and reran
the test suite successfully.

The Claude usage limit interrupted the final summary after PR
creation. One manual `continue` command was needed afterwards.

The unresolved CodeQL alert remained a separate security concern.

## Evaluation limitations

The benchmark compares complete workflows rather than isolated
language models.

The approaches differed in model, subscription, available tools,
repository-specific guidance and manual operator effort.

The Claude agent rules contained prior information relevant to
the evaluated cases, particularly optimistic concurrency. This
provided guidance that was not equally available to the Copilot runs.

Other limitations include:

- Only two cases and one run per case and approach.
- Different stopping conditions.
- Incomplete manual intervention records.
- Differences in first-attempt verification procedures.
- A usage-limit interruption after one Claude run.

The results demonstrate the behaviour of the evaluated workflows
in these cases. They do not establish general model superiority,
a reliable success rate or a universal productivity improvement.

## Automated C# reviewer

Issue #69 introduces shared agent rules and an additional
read-only Claude C# reviewer.

The reviewer evaluates proposed changes against:

- [SOUL.md](../SOUL.md)
- [Reviewer agent definition](../.claude/skills/issue-to-pr/agents/reviewer.md)
- [C# review prompt](../.claude/skills/issue-to-pr/prompts/review-csharp.md)
- Existing detailed repository rules

It is used in two places:

1. **Stage 7 of `/issue-to-pr`.** The orchestrator invokes the
   reviewer before the branch is pushed and repairs blocking
   findings (see [Workflow](#workflow)).
2. **GitHub Actions** on eligible pull requests targeting main,
   as an additional check of every pull request, including those
   written by people.

The four benchmark runs described above were conducted before
the reviewer was introduced. Their results must not be attributed
to the new reviewer.

Authenticated reviewer execution has not yet been verified because
the required Anthropic API authentication is not configured.

A future evaluation should test the reviewer against known
correct and defective C# changes, assess the relevance of its
findings and verify its read-only boundaries.

Setup instructions, permissions and verification requirements
are documented in [csharp-review.md](csharp-review.md).

## Conclusion

The benchmark demonstrates that the configured Claude issue-to-PR
workflow can produce pull requests with passing application tests
and limited human intervention in the evaluated cases.

The observed repair cycle demonstrates bounded automated recovery
from an incorrect test assumption.

However, passing tests do not guarantee correctness, adequate
coverage or security. Independent CI checks and human review
remain necessary.

The new automated C# reviewer is intended to complement those
checks. Its effectiveness requires a separate evaluation once
authentication has been configured.

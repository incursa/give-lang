# Contributing to Give

Start with the [issue forms](https://github.com/incursa/give-lang/issues/new/choose)
for a bug, feature, language proposal or research question. Search for an
existing issue first. Use synthetic data. Report security concerns
[privately](SECURITY.md). Read the [contributor agreement](CONTRIBUTOR-AGREEMENT.md)
before submitting code, including examples in an issue.

## Taking an issue

Plan one independently reviewable outcome per issue, branch and pull request.
For larger efforts, split a parent issue into smaller issues with their own
acceptance checks and dependencies. Keep the [roadmap](ROADMAP.md) focused
on priorities. A small correction such as a typo can go straight to a PR.

| Label | What happens next |
| --- | --- |
| `needs-triage` | A maintainer checks the report against current behavior and related work. |
| `needs-design` | Resolve the proposed rule and compatibility questions before implementation. |
| `ready` | A maintainer has approved the scope, acceptance checks and dependencies. Ask to take the issue. |
| `in-progress` | One assignee owns the change through implementation and review. |
| `blocked` | Record the dependency or decision needed to resume. |

Use one of these labels at a time on an open issue. Only maintainers mark
work `ready`. To claim it, confirm the assignee and replace `ready` with
`in-progress`. If you cannot assign yourself, ask a maintainer to do it.
Coordinate shared files using the [work area map](docs/work/README.md).

Branch from current `main` in your fork or working repository. Open a draft
PR against `main` and include `Closes #123` with the issue number. Use
`Refs #123` for a parent or partial change. Keep review fixes on that branch.
Request review once the acceptance checks pass. Maintainers squash merge
after review and required checks. Confirm the linked issue closed and
remove the merged branch if it remains. If a PR closes without a merge,
return the issue to triage or record what blocks it.

## Before submitting a change

Read the [contributor agreement](CONTRIBUTOR-AGREEMENT.md) before submitting
a pull request, patch or code in a comment. It covers documentation, examples
and tests as well as code. It includes a copyright assignment to the project
owner. Make sure you have authority to contribute the material.

For a change to language behavior, first check the [decision register](docs/decisions/README.md)
and [language reference](Experiments/DeveloperPreview/Language.md).
Describe the proposed rule and its effect on existing programs in an issue.
See the [work areas](docs/work/README.md) for related parts of the compiler
and the [code of conduct](CODE_OF_CONDUCT.md) for project discussions.

## Check your change

From the repository root, use a POSIX shell, the .NET 10 SDK, Python 3.11 or
later and Node.js. List the available suites and run the ones your change
affects. For example, to check the language and its guides, run

```sh
sh Experiments/Architecture/check.sh --list
sh Experiments/Architecture/check.sh language
python3 -IB Experiments/DeveloperPreview/links.py
python3 -IB scripts/check_licenses.py
python3 -IB scripts/test_licenses.py
git diff --check
```

Include a regression test with a fix. In the pull request, explain what changed,
which commands you ran and which targets you checked. Distinguish a checkout
test from a check of a packaged tool.

## Source headers and notices

Add these lines at the top of new Give implementation files. Use `#` in
scripts and workflows and `//` in C#, JavaScript and other C-style languages.
Keep a shebang and .NET file directives first.

```text
// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0
```

Stage new files before running the license check. It reads the tracked paths
and checks the files in the working tree. [REUSE.toml](REUSE.toml) covers
Give programs, benchmark sources and specific files whose line numbers,
embedded contents or hashes must stay stable. Keep mixed-source attributions
in the adjacent `.license` files. Preserve upstream copyright statements.

Identify the source, version, terms and modifications for third-party material.
Update the [third-party guide](docs/third-party.md) and [notices](NOTICE)
as needed. The **Licenses and notices** check reviews dependency changes
reported by GitHub, checks npm lockfiles and tests package contents. It
accepts MIT, ISC and Apache-2.0 dependencies automatically. Other terms
need review before changing the policy. Check vendored files and generated
output separately, including any additional notices required in a distribution.
For a checked-in WebAssembly image, identify its source, record its license
in `REUSE.toml` and pin its digest in [the checker](scripts/check_licenses.py).
The **Offline Mac package** job builds the Apple silicon base kit, extracts
its ZIP and checks the notices in the kit and in the applications it creates.

## Signing the agreement

The **Contributor Agreement** check looks at the pull request author and
commit authors. If it asks you to sign and you agree, post this exact text as
a new comment on the pull request.

```text
I have read the Incursa Contributor Agreement and I hereby assign my contribution rights as described.
```

Your comment is public. Incursa records your GitHub identity, the agreement
version and link, the comment, timestamps and the associated pull request,
commit and workflow run in a private signature store. Give checks signatures
for its own agreement version.

If a commit author is unlinked, check that the author email is associated
with the correct GitHub account. To rerun the check without signing, comment
`recheck contributor agreement`. Send agreement questions to
[oss@incursa.com](mailto:oss@incursa.com).

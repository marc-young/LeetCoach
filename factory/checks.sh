#!/usr/bin/env bash
# The repo's checks. Exit 0 only when the branch is fit to review.
#
# The gate runs this script from the main checkout with the job's worktree as
# the working directory. Keep it fast, deterministic and non-interactive: no
# watch modes, no prompts, nothing that rewrites files.
#
# The same commands as CLAUDE.md: the build treats warnings as errors
# (Directory.Build.props), and the tests include the real judge. SQL tests skip
# themselves when LocalDB isn't installed (SqlJudge.SkipUnlessAvailable).
#
# The Catalogue-wide tests judge all 544 Catalogue Problems and take most of the
# suite's ~25 minutes. They run only when the branch changes something they
# depend on (the paths below); otherwise the rest of the suite runs in a few
# minutes. FACTORY_CHECKS=full or FACTORY_CHECKS=fast overrides the choice.
set -euo pipefail

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# A change under any of these can change what a Catalogue Problem does in the judge.
catalogue_inputs() {
  case "$1" in
    data/* | \
    src/LeetCoach.Harness/* | \
    src/LeetCoach.Core/Common/* | src/LeetCoach.Core/Generation/* | src/LeetCoach.Core/Judging/* | \
    src/LeetCoach.Core/Problems/* | src/LeetCoach.Core/Workspace/* | \
    src/LeetCoach.Infrastructure/Catalogue/* | src/LeetCoach.Infrastructure/Judging/* | \
    src/LeetCoach.Infrastructure/Persistence/* | \
    tests/LeetCoach.Infrastructure.Tests/Catalogue* | tests/LeetCoach.Infrastructure.Tests/ProblemVerifierTests.cs | \
    tests/LeetCoach.Infrastructure.Tests/CultureSensitivity.cs | tests/LeetCoach.Infrastructure.Tests/Support.cs | \
    tests/LeetCoach.Infrastructure.Tests/SqlSupport.cs | \
    *.csproj | Directory.Build.props | Directory.Packages.props | global.json)
      return 0 ;;
  esac
  return 1
}

mode="${FACTORY_CHECKS:-}"
if [[ -n "$mode" && "$mode" != full && "$mode" != fast ]]; then
  echo "checks.sh: FACTORY_CHECKS must be full or fast, not '$mode'." >&2
  exit 2
fi
if [[ -z "$mode" ]]; then
  base="origin/$(python3 -c 'import json; print(json.load(open("factory/config.json"))["base_branch"])')"
  if ! fork=$(git merge-base "$base" HEAD 2>/dev/null); then
    mode=full
    echo "checks.sh: can't find where HEAD left $base; running the full suite." >&2
  else
    mode=fast
    # Committed on the branch, plus uncommitted and untracked work (the builder runs this before committing).
    while IFS= read -r path; do
      if [[ -n "$path" ]] && catalogue_inputs "$path"; then
        mode=full
        echo "checks.sh: $path can affect Catalogue Problems; running the full suite." >&2
        break
      fi
    done < <({ git diff --name-only "$fork"; git ls-files --others --exclude-standard; } | sort -u)
  fi
fi

dotnet build --nologo

case "$mode" in
  full)
    dotnet test --no-build ;;
  *)
    echo "checks.sh: no Catalogue inputs changed; skipping the Catalogue-wide tests." >&2
    dotnet test --no-build \
      --filter-not-method "LeetCoach.Infrastructure.Tests.ProblemVerifierTests.Every_catalogue_problem_verifies_and_reproduces_its_stored_large_case_outputs" \
      --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.Every_reference_solution_passes_every_test_case_with_headroom" \
      --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.A_linq_problem_passes_fluency_verification_unchanged" \
      --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.A_linq_problems_plain_solution_is_refused_by_its_answer_rules_at_the_loop" \
      --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.A_sql_problem_passes_relational_verification_unchanged" \
      --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueCultureTests.Every_culture_naive_variant_of_a_linq_reference_solution_fails_a_test_case" ;;
esac

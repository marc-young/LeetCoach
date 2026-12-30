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
# After the build, .habit-hooks/check.sh coaches the code smells this branch
# added (exit 1 on an enforced one), and a branch that changes habit-hooks config
# fails. Both report after the tests, so one round shows everything.
#
# The Catalogue-wide tests judge all 544 Catalogue Problems and take most of the
# suite's ~25 minutes. They run only when the branch changes something they
# depend on (the paths below); otherwise the rest of the suite runs in a few
# minutes. The gate leaves the choice to this script (gate_checks_mode "auto" in
# factory/config.local.json). FACTORY_CHECKS=full or fast overrides it; the builder uses fast.
set -euo pipefail

# The gate offers a file for the names of failing tests, for a factory/rerun.sh LeetCoach
# does not have. Project code must never see its path, or a branch could write to it.
unset FACTORY_FAILED_TESTS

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

base="origin/$(python3 -c 'import json; print(json.load(open("factory/config.json"))["base_branch"])')"
fork=$(git merge-base "$base" HEAD 2>/dev/null) || fork=""

# Committed on the branch, plus uncommitted and untracked work (the builder runs this before committing).
branch_changes() {
  { git diff --name-only "$fork"; git ls-files --others --exclude-standard; } | sort -u
}

if [[ -z "$mode" ]]; then
  if [[ -z "$fork" ]]; then
    mode=full
    echo "checks.sh: can't find where HEAD left $base; running the full suite." >&2
  else
    mode=fast
    while IFS= read -r path; do
      if [[ -n "$path" ]] && catalogue_inputs "$path"; then
        mode=full
        echo "checks.sh: $path can affect Catalogue Problems; running the full suite." >&2
        break
      fi
    done < <(branch_changes)
  fi
fi

# What decides which code smells habit-hooks reports, and how strictly. The gate's
# protected_paths only covers files that already exist, and a new file here (an
# override under .habit-hooks/, a nested .editorconfig turning a rule off) can
# switch a check off just as well. These are the user's to change, never a branch's.
habit_hooks_config() {
  case "$1" in
    .habit-hooks/* | .jscpd.json | .editorconfig | */.editorconfig | *.globalconfig) return 0 ;;
  esac
  return 1
}

config_changes=()
if [[ -z "$fork" ]]; then
  config_changes=("(can't tell what this branch changed: $base isn't an ancestor of HEAD)")
else
  while IFS= read -r path; do
    if [[ -n "$path" ]] && habit_hooks_config "$path"; then
      config_changes+=("$path")
    fi
  done < <(branch_changes)
fi
if [[ ${#config_changes[@]} -gt 0 && "${HABIT_HOOKS_CONFIG_CHANGE:-}" == approved ]]; then
  echo "checks.sh: HABIT_HOOKS_CONFIG_CHANGE=approved, so these habit-hooks config changes are allowed: ${config_changes[*]}" >&2
  config_changes=()
fi

dotnet build --nologo

# habit-hooks runs before the tests but reports after them, so its summary is the
# last thing in the log, where the gate's tail shows it. Its script comes from the
# checkout this file is in (the gate runs the main checkout's), so a branch can't
# change how it is judged.
habit_hooks_log="$(mktemp)"
trap 'rm -f "$habit_hooks_log"' EXIT
habit_hooks_code=0
HABIT_HOOKS_SOURCE=checks bash "$(dirname "${BASH_SOURCE[0]}")/../.habit-hooks/check.sh" >"$habit_hooks_log" 2>&1 || habit_hooks_code=$?

tests_code=0
case "$mode" in
  full)
    dotnet test --no-build || tests_code=$? ;;
  *)
    echo "checks.sh: no Catalogue inputs changed; skipping the Catalogue-wide tests." >&2
    dotnet test --no-build       --filter-not-method "LeetCoach.Infrastructure.Tests.ProblemVerifierTests.Every_catalogue_problem_verifies_and_reproduces_its_stored_large_case_outputs"       --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.Every_reference_solution_passes_every_test_case_with_headroom"       --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.A_linq_problem_passes_fluency_verification_unchanged"       --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.A_linq_problems_plain_solution_is_refused_by_its_answer_rules_at_the_loop"       --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueTests.A_sql_problem_passes_relational_verification_unchanged"       --filter-not-method "LeetCoach.Infrastructure.Tests.CatalogueCultureTests.Every_culture_naive_variant_of_a_linq_reference_solution_fails_a_test_case"       || tests_code=$? ;;
esac

echo
cat "$habit_hooks_log"
if [[ ${#config_changes[@]} -gt 0 ]]; then
  echo
  echo "checks.sh: FAIL: this branch changes habit-hooks config, which only the user changes:"
  printf '  %s
' "${config_changes[@]}"
  echo "Revert these. If a smell can't be fixed within this job, say so in build.md instead."
fi
if [[ $tests_code -ne 0 ]]; then
  echo "checks.sh: FAIL: dotnet test exited $tests_code (its output is above the habit-hooks report)."
  exit "$tests_code"
fi
if [[ ${#config_changes[@]} -gt 0 ]]; then
  exit 1
fi
exit "$habit_hooks_code"

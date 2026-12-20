# Verification Gates & Multi-Agent Worker Pool

Verification gates and **Worker Pool** lifecycle rules for `/implement`, `/implement-spec`, `/code-review`, and `/code-review-loop` (subagent model/role routing and `code-review-loop` are configured in `synthetic-core`; ticket claim and walkthrough comment rules live in [issue-tracker.md](issue-tracker.md)).

All commands run from the repository root using [test_executor.py](../../.agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py) (see [revit-tests](../../.agents/plugins/revit-development/skills/revit-tests/SKILL.md) for CLI flags and journal gating).

## Verification Gates

| Gate | Triggering Skills | Command | Completion Criterion |
| :--- | :--- | :--- | :--- |
| **Offline / Pre-review** | `code-review`, `code-review-loop` (Iteration 1) | `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic` | Exits `0` before spawning review subagents; a broken build or failing `Logic` suite fails here. |
| **Ticket / Fix-pass** | `implement`, `code-review-loop` (Step 2.4) | `test_executor.py --version Logic`, plus `test_executor.py --version <CURRENT_LATEST_VERSION>` when touching `Addin/` or Revit API seams | Exits `0` with zero NUnit failures and clean `--assert-clean` journal check ([revit-config.md](revit-config.md)). |
| **Branch / Integration** | `implement`, `implement-spec`, final sign-off | `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py` (omitting `--version`) | Exits `0` across `Logic` and all supported **Revit Versions** with passing `--assert-clean` checks. |

## Multi-Agent `implement-spec` & Worker Pool Orchestration

Git worktrees (`Workspace: "share"`) isolate source edits, while `test_executor.py` isolates per-target MSBuild outputs (`obj/`/`bin/`), discovers the main checkout's **Worker Pool** across worktrees (via `git rev-parse --git-common-dir`) with mutex-locked auto-build if artifacts are missing, and routes live **Revit Tests** through the detached **Worker Pool** and **Clean-Launch Shim** (see [ADR 0030](../adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)), preserving `output/Synthetic/`, **Local Deployment**, `CodeSigning`, desktop focus, and interactive Revit sessions.

- **Coordinator prompt pointer:** Include `"Load revit-tests to run tests"` in implementer subagent prompts so they load the runner playbook directly and stay on `test_executor.py`.
- **Concurrency cap & live scaling (`8` default, `16` ceiling):** Run **4–8 implementer subagents** in parallel by default. The **Worker Pool** defaults to an `8`-worker host-wide cap with fair round-robin queueing and per-worktree `ProjectRoot` isolation, and scales live between `1` and `16` via `tools/bin/RevitWorkerPool/RevitWorkerPool.exe scale --max-workers <1-16>` or `test_executor.py --max-workers <1-16>`.
- **Optional pre-warm (before Step 4):** When `tools/bin/RevitWorkerPool/RevitWorkerPool.exe` exists, pre-warm **Standby Workers** before dispatching implementers (or build standalone pool tooling first via `powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1`; lazy auto-start also boots the supervisor on the first `test_executor.py` run):
  ```powershell
  tools/bin/RevitWorkerPool/RevitWorkerPool.exe warm
  ```
- **Mandatory drain (after removing worktrees):** Drain the **Worker Pool** and verify `totalResident=0` so zero Revit worker processes remain:
  ```powershell
  tools/bin/RevitWorkerPool/RevitWorkerPool.exe drain --when-idle   # Graceful: finishes active runs, blocks new work
  tools/bin/RevitWorkerPool/RevitWorkerPool.exe drain --force       # Emergency: immediate zero-grace cancellation
  ```

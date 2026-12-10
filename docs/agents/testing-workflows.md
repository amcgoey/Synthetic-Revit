# Verification Gates & Multi-Agent Worker Pool

Verification gates and **Worker Pool** lifecycle rules for `/implement`, `/implement-spec`, `/code-review`, and `/code-review-loop` (subagent model/role routing and `code-review-loop` are configured in `synthetic-core`; ticket claim and walkthrough comment rules live in [issue-tracker.md](issue-tracker.md)).

All commands run from the repository root using [test_executor.py](../../.agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py) (see [revit-tests](../../.agents/plugins/revit-development/skills/revit-tests/SKILL.md) for CLI flags and journal gating).

## Verification Gates

| Gate | Triggering Skills | Command | Completion Criterion |
| :--- | :--- | :--- | :--- |
| **Offline / Pre-review** | `code-review`, `code-review-loop` (Iteration 1) | `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic` | Exits `0` before spawning review subagents; a broken build or failing `Logic` suite fails here. |
| **Ticket / Fix-pass** | `implement`, `code-review-loop` (Step 2.4) | `--version Logic`, plus `--version <CURRENT_LATEST_VERSION>` when touching `Addin/` or Revit API seams | Exits `0` with zero NUnit failures and clean `--assert-clean` journal check ([revit-config.md](revit-config.md)). |
| **Branch / Integration** | `implement`, `implement-spec`, final sign-off | `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py` (omitting `--version`) | Exits `0` across `Logic` and all supported **Revit Versions** with passing `--assert-clean` checks. |

## Multi-Agent `implement-spec` & Worker Pool Orchestration

Git worktrees (`Workspace: "share"`) isolate source edits, while `test_executor.py` isolates per-target MSBuild outputs (`obj/`/`bin/`) and routes live **Revit Tests** through the detached **Worker Pool** and **Clean-Launch Shim** (see [ADR 0030](../adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)), preserving `output/Synthetic/`, **Local Deployment**, `CodeSigning`, desktop focus, and interactive Revit sessions.

- **Concurrency cap:** Run **4–8 implementer subagents** in parallel; the **Worker Pool** enforces an `8`-worker host-wide cap with fair round-robin queueing and per-worktree `ProjectRoot` isolation.
- **Optional pre-warm (before Step 4):** When `tools/bin/RevitWorkerPool/RevitWorkerPool.exe` exists, pre-warm **Standby Workers** before dispatching implementers (or build standalone pool tooling first via `powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1`; lazy auto-start also boots the supervisor on the first `test_executor.py` run):
  ```powershell
  tools/bin/RevitWorkerPool/RevitWorkerPool.exe warm
  ```
- **Mandatory drain (after removing worktrees):** Drain the **Worker Pool** and verify `totalResident=0` so zero Revit worker processes remain:
  ```powershell
  tools/bin/RevitWorkerPool/RevitWorkerPool.exe drain --when-idle   # Graceful: finishes active runs, blocks new work
  tools/bin/RevitWorkerPool/RevitWorkerPool.exe drain --force       # Emergency: immediate zero-grace cancellation
  ```

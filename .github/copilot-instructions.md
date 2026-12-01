# Copilot Instructions

## Project Guidelines
- When asking the user to run terminal commands, append `2>&1 | clip` so the output is copied to the clipboard, because the user can't manually copy terminal output. Ask for one command at a time.
- Save markdown files the user asks to create (step notes, hand-offs) in the repo-root 'steps' folder. Save explanatory/analysis notes (e.g., load test comparison write-ups) in the repo 'docs' folder. The 'steps' folder is only for the general plan and milestones achieved for each item.
- After editing non-Markdown files (e.g., .bicep, .json, .yml), verify the file size or a key line on disk. If the change is missing, write the file directly to disk from the terminal (for multi-line content, create a temp .txt file and splice it in), then delete the temp file.
- For Bicep files and any deployment code, the goal is to run this solution in Azure. Delete only what is contradictory or made dead by our own changes. If something looks unused but might be needed later for the Azure deployment, leave it and flag it instead of deleting it.
- For file writes in this repo, write each file with `create_file` in a single call, read it back with `get_file`, and check the last line to catch truncation. Use the terminal only once per batch as a fallback. If the terminal fails (e.g., 'A task was canceled'), stop, say so in one line, and give the user one command to run with `2>&1 | clip`. Report progress in small steps so the user can tell whether work is in progress.

## Decision-Making Guidelines
- Make small design decisions autonomously and go with the recommended option; only ask the user if a choice would break a hard rule in the master plan (e.g., breaks the local Docker profile or causes significant Azure cost).
- Keep communication minimal to save context.
- Do not worry about git commits, branches, or merges; the user handles all git operations. Do not remind the user to commit.
- Don't run long-running scripts (e.g., local\start-local.ps1) or read their background terminal output yourself; ask the user to run them and report any problems, to save context tokens.

## File Creation & Markdown Reliability Rules

When creating or modifying Markdown (`.md`) files or files outside standard `.csproj` projects (such as `.github/` or `docs/`):

1. **Always verify disk persistence:** Immediately after using a file-editing tool, run a terminal command (`Test-Path <filepath>` and `Get-Item <filepath> | Select-Object Name, Length`) to confirm the file exists on disk and is non-empty.
2. **Fallback to PowerShell on failure:** If the file does not exist on disk or has a length of `0`, do not retry the standard file-editing tool. Instead, write the content directly to disk using PowerShell (`Set-Content -Path "<filepath>" -Encoding utf8 -Value @' ... '@`) and verify again.
3. **Avoid nested fence truncation:** When writing Markdown containing code blocks, use four backticks (` ```` `) for outer wrappers or write via a PowerShell here-string (`@' ... '@`) so triple-backtick fences do not prematurely close the payload.

# Notes for Claude

## Branches
- `master` belongs to Simon. Never commit, merge or push to it, Simon merges `claude/master` into it.
- `claude/master` collects all finished work of Claude. Changes only get there by merging a topic branch.
- Every change gets its own branch `claude/<description>`, for example `claude/timeline-zoom`, started from `claude/master`.
- Commit regularly on these branches: one commit for every step that builds, not a single one at the end.
- When a change is finished and tested, merge its branch into `claude/master` with `--no-ff` and push both.
- Before starting something new, merge `master` into `claude/master` if it contains new commits.

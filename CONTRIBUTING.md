# Contributing to DriveSpace

## Reproduce first

A small directory or archive that reproduces a size mismatch, a filesystem type and expected vs. observed totals are useful. Replace filenames with invented ones.

Open an issue with the smallest example you can share. Leave out usernames, full paths, serial numbers, recovery keys, real logs and private data. For a security issue, use GitHub private vulnerability reporting when available.

## Change and test

1. Start a branch from main. Keep unrelated changes separate.
2. Add a test for the behavior you changed, including a failure case where possible.
3. Run `pwsh -NoProfile -File ./Test-Storage.ps1` and `dotnet build -c Release`. See the README for prerequisites.
4. Describe the observable change, your test environment and any untested cases in the pull request. Please leave generated files out of Git.

Keep scanning and archive browsing read-only.

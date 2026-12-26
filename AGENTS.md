# Shared CI

Keep workflow_call inputs backwards compatible. Test changes in a branch before updating consumers.
Never publish on a branch, PR, release event or manual dispatch. Only the publish workflow gets packages: write.
Do not check out or execute caller scripts in the publish job. Keep caller references pinned to reviewed commits.
Document changes to the contract in README.md.

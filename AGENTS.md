# AGENTS.md — `AI-CreditPulse`

## Standing Deployment Policy
- **No GitHub deployments:** Do not configure or use GitHub Actions deployment pipelines, GitHub-hosted deploy triggers, or GitHub-based release workflows.
- **Mini PC is the deploy host:** GitHub is source control only. Run all builds, verification checks, and deployments directly from the Mini PC.
- Existing `.github/workflows/{macos.yml,windows.yml}` are OS-specific build/artifact verification workflows only; do not convert them into deployment or release pipelines.

# ✨ Contributing to the AI Community Toolkit

Thank you for exhibiting interest in contributing to the AI Community Toolkit. The team is delighted to welcome you on board to our exciting and growing project. Any contribution or value added goes a long way toward enhancing the project!

In the next few steps, you will be able to see a glimpse of ways you can contribute to the AI Community Toolkit.

## ❔ Questions <a name="question"></a>

To ensure that the maintainers are able to manage issues, bugs and questions please use the GitHub Issues to report problems with the toolkit, and use GitHub Discussions for general questions.

## 🐛 Fix a Bug <a name="bug"></a>

If you find any bug, you can help the community by [submitting an issue](https://github.com/CommunityToolkit/AI/issues/new?template=bug_report.md&labels=bug+:bug:&title=[Bug]). Once the issue is filed, feel free to start working on the PR and submit a PR.

## 🙋 Help Wanted <a name="help"></a>

The AI Community Toolkit also has a list of issues that are labeled as [help wanted](https://github.com/CommunityToolkit/AI/labels/help%20wanted). The level of complexity in the list can vary but if you have an advanced level of programming experience, feel free to jump in to solve these issues.

## 📬 Add New Feature <a name="feature"></a>

-   To contribute a new feature, fill out the [Feature Request Template](https://github.com/CommunityToolkit/AI/issues/new?template=feature_proposal.yml) and provide detailed information to express the proposal.
-   Once the Feature Request is submitted, it will be open for discussion.
-   If it gets approved by the team, proceed to submit a PR of the proposed Feature.
-   If the PR contains an error-free code and the reviewer signs off, the PR will be merged.

## 🚀 Create, Submit or Review Pull Request <a name="pr"></a>

Anyone can create a Pull Request by forking the AI Community Toolkit Repository. Here is how you can [Create a Pull Request from fork](https://help.github.com/en/github/collaborating-with-issues-and-pull-requests/creating-a-pull-request-from-a-fork). Once you fork the AI Community Toolkit repo, it is essential to create all changes in the feature branch of your forked repository. If you have the changes in the forked feature branch, you can then create a Pull Request in the main AI Community Toolkit.

## DocumentExtraction

Build and test from the repository root with the SDK from `global.json`:

```shell
dotnet restore DocumentExtraction/DocumentExtraction.slnf
dotnet build DocumentExtraction/DocumentExtraction.slnf -c Release --no-restore
dotnet test DocumentExtraction/DocumentExtraction.slnf -c Release --no-build --no-restore
```

Releases are triggered by tags: `document-extraction/<Provider>/v<version>` for one provider or
`document-extraction/v<version>` for all of them. The tag version must match the project
`<Version>`. The workflow builds, tests and packs, then publishes to NuGet.org after approval of the
`nuget-release-gate` environment.

## 💙 Thank You

**Thank you so much for contributing to this amazing project. We hope you will continue to add value and find yourself as a highly reliable source to the AI Community Toolkit.**

## Code of Conduct

Please see our [Code of Conduct](CODE_OF_CONDUCT.md).

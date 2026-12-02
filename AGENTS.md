# 仓库协作规范

## 本地构建规范

- 只要用户提到代码修改、编辑、修复或功能实现，改动完成后必须执行 `powershell -ExecutionPolicy Bypass -File .\scripts\local-build.ps1` 构建项目。
- 将 `scripts\local-build.ps1` 视为唯一的标准本地构建命令，其会在 `bin\Release\GatewaySwitch-yyyy-MM-dd-HHmmss` 下生成带时间戳的 Release 构建产物。
- 完成后需汇报生成的构建输出目录路径以及构建是否成功。

## Git 提交规范（Conventional Commits）

遵循社区 [Conventional Commits 1.0.0](https://www.conventionalcommits.org/zh-hans/v1.0.0/) 规范，提交信息必须使用**简体中文**编写：

```text
<type>(<scope>): <subject>

[可选正文：说明改动背景、动机与影响范围]

[可选页脚：BREAKING CHANGE / 关联 Issue]
```

- **常用类型（`type`）**：
  - `feat`：新增功能
  - `fix`：修复缺陷
  - `refactor`：代码重构（既不新增功能也不修复缺陷）
  - `perf`：性能优化
  - `docs`：文档或发布说明更新
  - `test`：补充或修改回归/单元测试
  - `build`：构建脚本或依赖变更
  - `ci`：CI/CD 工作流配置变更
  - `chore`：日常维护与其他杂项
- **作用域（`scope`，可选）**：如 `routing`、`dns`、`ui`、`profiles`、`macos`、`scripts` 等。
- **标题要求（`subject`）**：
  - 使用简体中文，言简意赅，建议不超过 50 字，末尾不加句号。
  - 直接描述本次改动的核心行为，避免笼统表述（如“修改代码”“更新文件”）。
- **破坏性变更**：在 `type`（或 `(scope)`）后加 `!`，并在页脚注明 `BREAKING CHANGE: <说明与迁移方式>`。
- **示例**：
  - `feat(profiles): 支持按 SSID 自动记住网络配置并联动自动启用旁路由`
  - `fix(routing): 修复高 Metric IPv6 RA 路由触发误判冲突的问题`
  - `perf(switch): 区分已连网与断网场景缩短切网防抖时间`

## Release 文字说明规范

发布说明遵循语义化版本（[SemVer](https://semver.org/lang/zh-CN/)，`vMAJOR.MINOR.PATCH`）与 [Keep a Changelog](https://keepachangelog.com/zh-CN/) 社区风格，统一使用**简体中文**编写，归档于 `docs/releases/vX.Y.Z.md` 并与 GitHub Release 正文保持一致。

- **文档结构模板**（无对应内容的章节可省略）：

```markdown
# vX.Y.Z - <一句话概括本版本核心主题>

## 新增功能
- **<功能名称>**：<说明面向用户的能力与使用方式>

## 问题修复
- **<问题概述>**：<说明修复了什么场景下的什么问题>

## 改进与优化
- **<优化项>**：<说明体验、性能、稳定性或兼容性提升>

## 破坏性变更与升级说明
- **<变更点>**：<说明影响范围及用户迁移/注意事项>

## 验证与说明
- 回归测试：`scripts\run-regression.ps1` 验证结果
- 构建与实机验证：Release 构建及关键场景验证说明
```

- **编写原则**：
  - 面向最终用户与维护者，提炼改动价值，不要直接粘贴原始 `git log` 列表。
  - 每条变更采用 `- **关键词**：具体说明` 格式，保持条目精炼、重点突出。
  - 若涉及配置结构迁移、权限变化或旧版备份兼容，必须在正文或升级说明中明确提示。

#!/usr/bin/env python3
"""Project-local development/CI entrypoint. No automatic setup or publication."""

import argparse
from pathlib import Path
import sys

from workflow_lib import (
    asset_audit, checks, code_audit, codegen, config_audit, docs_audit, domains, preflight, regression, release,
)
from workflow_lib.core import (
    Context, Run, WorkflowError, approve, blocked, clean_runs, project_lock, read_json, redact, render_report,
)
from workflow_lib.unity import Unity


def parser():
    root = argparse.ArgumentParser(description=__doc__)
    root.add_argument("--project", type=Path, help="Explicit Unity project root (default: this script's project).")
    root.add_argument("--repo-mode", choices=("auto", "framework", "project"), default="auto",
                      help="Repository mode: auto (detect), framework (monorepo), or project (standalone).")
    root.add_argument("--unity-exe", type=Path, help="Explicit Unity Editor executable path for batchmode backend.")
    commands = root.add_subparsers(dest="command", required=True)
    commands.add_parser("doctor", help="Read-only environment and project connection preflight.")
    commands.add_parser("check", help="Validate instructions, links, summary docs, and deterministic unit tests.")
    clean = commands.add_parser("clean-runs", help="Prune historical .codex/runs/ directories while preserving approvals.")
    clean.add_argument("--keep-last", type=int, default=30, help="Always keep the newest N runs (default: 30).")
    clean.add_argument("--keep-days", type=int, default=14, help="Always keep runs newer than D days (default: 14).")
    clean.add_argument("--include-failed", action="store_true", help="Also prune failed/incomplete historical runs.")
    clean.add_argument("--dry-run", action="store_true", help="Report removable runs without deleting anything.")
    docs_audit_cmd = commands.add_parser("docs-audit", help="Zero-dependency audit of conversation-summaries and code-research.")
    docs_audit_cmd.add_argument("--strict", action="store_true", help="Fail if any budget or naming warnings are present.")
    docs_audit_cmd.add_argument("--include-wiki", action="store_true", help="Also run RepoWiki link and orphan page audit.")
    docs_audit_cmd.add_argument("--archive-candidates", action="store_true", help="List read-only archive candidates with suggested target paths.")
    wiki_audit_cmd = commands.add_parser("wiki-audit", help="Zero-dependency RepoWiki link, orphan page, and sensitive path audit.")
    wiki_audit_cmd.add_argument("--strict", action="store_true", help="Fail on broken relative links or orphan pages.")
    pf_cmd = commands.add_parser("preflight", help="Change-aware minimal verification routed by Git/SVN diff.")
    pf_cmd.add_argument("--staged", action="store_true", help="Inspect only staged Git changes.")
    pf_cmd.add_argument("--base", help="Compare against a Git base ref (base...HEAD).")
    pf_cmd.add_argument("--paths", nargs="+", help="Explicit project-relative paths instead of VCS diff.")
    pf_cmd.add_argument("--skip-build", action="store_true", help="Skip dotnet build even when C# files changed.")
    cc_cmd = commands.add_parser("commit-check", help="Pre-commit hygiene check for secrets, temp scripts, .cs BOM/CRLF, and message format.")
    cc_cmd.add_argument("--message-file", type=Path, help="Optional commit message file to validate.")
    cc_cmd.add_argument("--staged", action="store_true", help="Inspect only staged Git changes.")
    cc_cmd.add_argument("--paths", nargs="+", help="Explicit project-relative paths to check.")
    cc_cmd.add_argument("--strict", action="store_true", help="Treat warnings (CRLF, non-Chinese subject, generated-only edits) as failures.")
    code_audit_cmd = commands.add_parser("code-audit", help="Zero-dependency static C#/asmdef audit against TEngine Fork rules.")
    code_audit_cmd.add_argument("--paths", nargs="+", help="Optional files or directories to audit instead of default roots.")
    code_audit_cmd.add_argument("--strict", action="store_true", help="Treat warnings as failures.")
    config_audit_cmd = commands.add_parser("config-audit", help="Zero-dependency audit of YooAsset/UpdateSetting/RuntimeConfig/Codegen.")
    config_audit_cmd.add_argument("--release-check", action="store_true", help="Upgrade release-blocking warnings (stale StreamingAssets, loopback endpoints) to errors.")
    config_audit_cmd.add_argument("--strict", action="store_true", help="Treat remaining warnings as failures.")
    asset_audit_cmd = commands.add_parser("asset-audit", help="Zero-dependency audit of .meta, GUID uniqueness, offline Missing Script, and UI prefabs.")
    asset_audit_cmd.add_argument("--paths", nargs="+", help="Optional .prefab/.unity files or directories to scan.")
    asset_audit_cmd.add_argument("--strict", action="store_true", help="Treat warnings as failures.")
    verify = commands.add_parser("verify", help="Run the selected validation profile.")
    verify.add_argument("--profile", choices=("docs", "code", "unity", "full"), required=True)
    verify.add_argument("--test-filter", default="TEngine.Workflow", help="Explicit test selection, never all third-party tests.")
    verify.add_argument("--filter-type", choices=("assembly", "testName", "category"), default="assembly")
    verify.add_argument("--timeout", type=int, default=300)
    verify.add_argument("--asset", action="append", default=[], help="Explicit asset path to validate; repeat as needed.")
    verify.add_argument("--with-luban", action="store_true", help="Explicitly enable Luban stages in full profile.")
    approval = commands.add_parser("approve", help="Record a human confirmation after reviewing a preview.")
    approval.add_argument("--plan", required=True, type=Path)
    approval.add_argument("--by", required=True)
    approval.add_argument("--reason", required=True, help="Reference to the actual user/CI approval.")
    approval.add_argument("--high-risk", action="store_true")
    report = commands.add_parser("report", help="Render only already-recorded evidence.")
    report.add_argument("--run", required=True, type=Path)
    unity = commands.add_parser("unity", help="Audited project-bound Unity operations.")
    sub = unity.add_subparsers(dest="action", required=True)
    sub.add_parser("list")
    for action in ("query", "preview"):
        command = sub.add_parser(action)
        command.add_argument("name")
        command.add_argument("--params-file", type=Path)
    apply = sub.add_parser("apply")
    apply.add_argument("--plan", type=Path, required=True)
    apply.add_argument("--approval", type=Path, required=True)
    runtime = sub.add_parser("runtime-status", help="Read a specifically located Development Player.")
    runtime.add_argument("--runtime-path", type=Path, required=True)
    luban = commands.add_parser("luban", help="Validate or explicitly authorize the existing client export.")
    sub = luban.add_subparsers(dest="action", required=True)
    sub.add_parser("validate")
    sub.add_parser("test", help="Run both real exporters against isolated regression fixtures.")
    preview = sub.add_parser("preview")
    preview.add_argument("--mode", choices=("lazyload", "standard"), default="lazyload")
    apply = sub.add_parser("apply")
    apply.add_argument("--plan", type=Path, required=True)
    apply.add_argument("--approval", type=Path, required=True)
    ui = commands.add_parser("ui", help="Bake local HTML; preview or apply a Unity prefab operation.")
    sub = ui.add_subparsers(dest="action", required=True)
    sub.add_parser("test", help="Run isolated browser image/font/viewport regressions.")
    bake = sub.add_parser("bake")
    bake.add_argument("input", type=Path)
    bake.add_argument("--width", type=int, default=1920)
    bake.add_argument("--height", type=int, default=1080)
    preview = sub.add_parser("preview")
    preview.add_argument("--json", type=Path, required=True)
    preview.add_argument("--config", required=True)
    preview.add_argument("--prefab", required=True)
    preview.add_argument("--legacy-text", action="store_true", help="Explicit UGUI Text, not an automatic TMP fallback.")
    apply = sub.add_parser("apply")
    apply.add_argument("--plan", type=Path, required=True)
    apply.add_argument("--approval", type=Path, required=True)
    rel = commands.add_parser("release", help="Controlled release preflight, CLIBridge preview/apply, and artifact diff.")
    rel_sub = rel.add_subparsers(dest="action", required=True)
    rel_pre = rel_sub.add_parser("preflight", help="Run offline release readiness gates before building.")
    rel_pre.add_argument("--target", default="StandaloneWindows64", help="Build target (StandaloneWindows64, StandaloneLinux64, Android, etc.).")
    rel_pre.add_argument("--skip-build", action="store_true", help="Skip dotnet solution build in preflight.")
    rel_prev = rel_sub.add_parser("preview", help="Validate request JSON and create a high-risk approval plan.")
    rel_prev.add_argument("--config", type=Path, required=True, help="Path to CLIBridge request JSON.")
    rel_apply = rel_sub.add_parser("apply", help="Execute approved TEngine.CLIBridge.Run via headless Unity batchmode.")
    rel_apply.add_argument("--plan", type=Path, required=True)
    rel_apply.add_argument("--approval", type=Path, required=True)
    rel_apply.add_argument("--timeout", type=int, default=1800)
    rel_diff = rel_sub.add_parser("diff", help="Compare package/player/bundle sizes between two releases.")
    rel_diff.add_argument("--base", type=Path, required=True, help="Base run directory, build-result.json, or artifact directory.")
    rel_diff.add_argument("--head", type=Path, required=True, help="Head run directory, build-result.json, or artifact directory.")
    rel_diff.add_argument("--max-growth-mb", type=float, default=20.0, help="Warn when growth exceeds this threshold in MB.")
    rel_diff.add_argument("--strict", action="store_true", help="Fail when size growth exceeds threshold.")
    cg = commands.add_parser("codegen", help="Headless Unity code generation via WorkflowBatchBridge (preview -> approve -> apply).")
    cg_sub = cg.add_subparsers(dest="action", required=True)
    cg_prev = cg_sub.add_parser("preview", help="Create a codegen approval plan.")
    cg_prev.add_argument("--target", choices=codegen.VALID_TARGETS, required=True)
    cg_prev.add_argument("--output-dir", help="Optional output directory override (for databinding).")
    cg_prev.add_argument("--build-target", help="Optional Unity BuildTarget override (for hotfix-dll).")
    cg_apply = cg_sub.add_parser("apply", help="Execute approved codegen target via headless Unity batchmode.")
    cg_apply.add_argument("--plan", type=Path, required=True)
    cg_apply.add_argument("--approval", type=Path, required=True)
    cg_apply.add_argument("--verify-build", action="store_true", help="Run dotnet build after codegen succeeds.")
    cg_apply.add_argument("--timeout", type=int, default=600)
    return root


def dispatch(run, args):
    if args.command == "doctor":
        checks.doctor(run)
    elif args.command == "check":
        run.step("summary-docs-audit", lambda: checks.summary_docs(run.context))
        run.step("skill-and-document-structure", lambda: checks.structure(run.context))
        run.step("workflow-unit-tests", lambda: checks.unit_tests(run))
    elif args.command == "clean-runs":
        run.step("clean-runs", lambda: clean_runs(
            run.context,
            keep_last=args.keep_last,
            keep_days=args.keep_days,
            include_failed=args.include_failed,
            dry_run=args.dry_run,
            exclude_run_id=run.path.name,
        ))
    elif args.command == "docs-audit":
        run.step("summary-docs-audit", lambda: checks.summary_docs(
            run.context,
            strict=args.strict,
            include_wiki=args.include_wiki,
            archive_candidates_only=args.archive_candidates,
        ))
    elif args.command == "wiki-audit":
        run.step("wiki-audit", lambda: docs_audit.audit_wiki(run.context.project, strict=args.strict))
    elif args.command == "preflight":
        preflight.preflight(
            run,
            staged=args.staged,
            base_ref=args.base,
            paths=args.paths,
            skip_build=args.skip_build,
        )
    elif args.command == "commit-check":
        run.step("commit-check", lambda: preflight.commit_check(
            run.context,
            message_file=args.message_file,
            staged=args.staged,
            paths=args.paths,
            strict=args.strict,
        ))
    elif args.command == "code-audit":
        run.step("code-audit", lambda: code_audit.audit(run.context, paths=args.paths, strict=args.strict))
    elif args.command == "config-audit":
        run.step("config-audit", lambda: config_audit.audit(run.context, release_check=args.release_check, strict=args.strict))
    elif args.command == "asset-audit":
        run.step("asset-audit", lambda: asset_audit.audit(run.context, paths=args.paths, strict=args.strict))
    elif args.command == "verify":
        if args.timeout < 1 or not args.test_filter.strip():
            raise WorkflowError("Timeout and test filter must be nonempty/positive.")
        checks.verify(
            run, args.profile, args.test_filter, args.filter_type, args.timeout, args.asset,
            with_luban=args.with_luban,
        )
    elif args.command == "approve":
        run.step("approval-record", lambda: approve(run, args.plan, args.by, args.reason, args.high_risk))
    elif args.command == "unity":
        unity = Unity(run)
        with project_lock(run.context):
            if args.action == "list":
                run.step("registered-commands", unity.discover)
            elif args.action == "runtime-status":
                run.step("runtime-status", lambda: runtime_status(unity, args.runtime_path))
            elif args.action == "apply":
                run.step("unity-mutation", lambda: unity.apply(read_json(args.plan), args.approval))
            else:
                params = read_json(args.params_file) if args.params_file else {}
                if args.action == "preview" and args.name == "tengine_bake_ugui":
                    run.step("unity-preview", lambda: domains.ui_preview(
                        run, params["json_path"], params["config_path"], params["output_path"], params.get("legacy_text", False)))
                else:
                    method = unity.query if args.action == "query" else unity.preview
                    run.step("unity-" + args.action, lambda: method(args.name, params))
    elif args.command == "luban":
        with project_lock(run.context):
            if args.action == "validate":
                run.step("luban-validation", lambda: domains.luban_validate(run))
            elif args.action == "test":
                run.step("luban-regression", lambda: regression.luban(run))
            elif args.action == "preview":
                run.step("luban-preview", lambda: domains.luban_preview(run, args.mode))
            else:
                result = run.step("luban-export", lambda: domains.luban_apply(run, read_json(args.plan), args.approval))
                if result["status"] == "passed":
                    run.step("solution-build", lambda: checks.build(run))
                    run.step("editor-compilation", lambda: Unity(run).recompile(300))
    elif args.command == "ui":
        if args.action == "test":
            run.step("browser-regression", lambda: regression.browser(run))
        elif args.action == "bake":
            run.step("browser-bake", lambda: domains.ui_bake(run, args.input, args.width, args.height))
        else:
            with project_lock(run.context):
                if args.action == "preview":
                    run.step("prefab-preview", lambda: domains.ui_preview(run, args.json, args.config, args.prefab, args.legacy_text))
                else:
                    run.step("prefab-bake", lambda: Unity(run).apply(read_json(args.plan), args.approval))
    elif args.command == "release":
        if args.action == "preflight":
            release.preflight(run, target=args.target, run_build=not args.skip_build)
        elif args.action == "diff":
            run.step("release-diff", lambda: release.diff(args.base, args.head, max_growth_mb=args.max_growth_mb, strict=args.strict))
        else:
            with project_lock(run.context):
                if args.action == "preview":
                    run.step("release-preview", lambda: release.preview(run, args.config))
                else:
                    run.step("release-apply", lambda: release.apply(run, read_json(args.plan), args.approval, timeout=args.timeout))
    elif args.command == "codegen":
        with project_lock(run.context):
            if args.action == "preview":
                run.step("codegen-preview", lambda: codegen.preview(run, args.target, output_dir=args.output_dir, build_target=args.build_target))
            else:
                run.step("codegen-apply", lambda: codegen.apply(run, read_json(args.plan), args.approval, verify_build=args.verify_build, timeout=args.timeout))


def runtime_status(unity, path):
    from workflow_lib.unity import decode_response
    path = path.resolve()
    value = decode_response(unity.raw(["command", "--runtime-path", str(path), "runtime_status"]))
    if not isinstance(value, dict):
        blocked("Runtime status has no verifiable working directory.")
    actual = value.get("workingDirectory") or value.get("WorkingDirectory")
    if not actual or Path(actual).resolve() != path:
        blocked("Runtime working directory differs from the explicitly requested Player.")
    return value


def main(argv=None):
    args = parser().parse_args(argv)
    if sys.version_info < (3, 11):
        print("Python 3.11 or newer is required.", file=sys.stderr)
        return 2
    if args.command == "report":
        try:
            status = render_report(args.run)
            print(f"{status}: {args.run / 'report.md'}")
            return {"passed": 0, "failed": 1, "blocked": 2}[status]
        except (OSError, WorkflowError, KeyError) as exc:
            print(str(exc), file=sys.stderr)
            return 2
    try:
        context = Context(args.project, repo_mode=args.repo_mode, unity_exe=args.unity_exe)
    except WorkflowError as exc:
        print(str(exc), file=sys.stderr)
        return 2
    run = Run(context, " ".join(argv if argv is not None else sys.argv[1:]))
    try:
        dispatch(run, args)
    except WorkflowError as exc:
        run.data["steps"].append({"name": "dispatch", "status": exc.status, "message": str(exc), "required": True})
    except KeyboardInterrupt:
        run.data["steps"].append({"name": "interrupted", "status": "blocked", "message": "Inspect in-flight operation before retrying.", "required": True})
    except Exception as exc:
        run.data["steps"].append({"name": "unexpected-error", "status": "failed", "message": f"{type(exc).__name__}: {exc}", "required": True})
    code = run.finish()
    print(f"{run.data['status']}: {run.path / 'report.md'}")
    for step in redact(run.data)["steps"]:
        print(f"  {step['name']}: {step['status']}")
        if step.get("message"):
            print("    " + step["message"])
        elif step.get("result") and args.command not in ("verify", "check", "doctor", "preflight"):
            res = step["result"]
            if isinstance(res, dict) and "countsByRule" in res:
                summary = {
                    k: res[k]
                    for k in ("scannedFiles", "scannedAsmdefs", "scannedYamlAssets", "scannedUiPrefabs",
                              "errorCount", "warningCount", "suppressedCount", "countsByRule")
                    if k in res
                }
                print("    " + str(summary))
            elif isinstance(res, dict) and "pageCount" in res and "orphanPages" in res:
                summary = {
                    "pageCount": res["pageCount"],
                    "entryFile": res["entryFile"],
                    "reachableCount": res["reachableCount"],
                    "orphanCount": len(res["orphanPages"]),
                    "errorCount": res["errorCount"],
                    "warningCount": res["warningCount"],
                }
                print("    " + str(summary))
            else:
                print("    " + str(res))
    return code


if __name__ == "__main__":
    raise SystemExit(main())

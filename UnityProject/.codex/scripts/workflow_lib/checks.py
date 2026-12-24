"""Offline structure checks and verification profiles."""

import importlib.util
from pathlib import Path
import re
import shutil
import sys
import xml.etree.ElementTree as ET
from urllib.parse import unquote, urlsplit

from .core import WorkflowError, blocked, project_lock, require_success
from . import docs_audit
from .unity import Unity, UnityBatchmode, detect_unity_backend, find_unity_executable, has_unity_lockfile


CORE_SKILLS = ("tengine-dev", "unity-cli", "luban-dev", "html-to-ugui")
FRAMEWORK_ONLY_SKILLS = ("fork-docs",)
SKILLS = CORE_SKILLS


def dependencies(*names):
    missing = [name for name in names if importlib.util.find_spec(name) is None]
    if missing:
        blocked("Missing optional dependencies: " + ", ".join(missing) + ". Install explicitly from the documented requirements.")


def _parse_simple_yaml(text: str):
    """Lightweight indentation-based YAML subset parser for SKILL.md frontmatter and openai.yaml."""
    root: dict = {}
    stack: list[tuple[int, dict]] = [(-1, root)]
    for raw_line in text.splitlines():
        if not raw_line.strip() or raw_line.lstrip().startswith("#"):
            continue
        indent = len(raw_line) - len(raw_line.lstrip(" "))
        stripped = raw_line.strip()
        if ":" not in stripped:
            continue
        key, raw_val = stripped.split(":", 1)
        key = key.strip().strip("'\"")
        val = raw_val.strip()
        while len(stack) > 1 and indent <= stack[-1][0]:
            stack.pop()
        target = stack[-1][1]
        if val == "":
            nested: dict = {}
            target[key] = nested
            stack.append((indent, nested))
        else:
            if (val.startswith('"') and val.endswith('"')) or (val.startswith("'") and val.endswith("'")):
                parsed = val[1:-1]
            else:
                val_no_comment = val.split(" #", 1)[0].strip()
                lower = val_no_comment.lower()
                if lower == "true":
                    parsed = True
                elif lower == "false":
                    parsed = False
                elif lower in ("null", "~"):
                    parsed = None
                else:
                    parsed = val_no_comment
            target[key] = parsed
    return root


def _load_yaml(text: str):
    if importlib.util.find_spec("yaml") is not None:
        import yaml
        return yaml.safe_load(text)
    return _parse_simple_yaml(text)


def _iter_markdown_targets(text: str):
    if importlib.util.find_spec("markdown_it") is not None:
        from markdown_it import MarkdownIt
        parser = MarkdownIt()
        for token in parser.parse(text):
            for child in token.children or []:
                if child.type not in ("link_open", "image"):
                    continue
                target = child.attrGet("href" if child.type == "link_open" else "src") or ""
                yield target
        return
    for _line_no, raw_target in docs_audit.iter_markdown_links(text):
        yield raw_target.split()[0].strip("<>")


def _validate_openai_yaml(name: str, yaml_path: Path, errors: list[str]) -> None:
    try:
        ui = _load_yaml(yaml_path.read_text(encoding="utf-8-sig"))
        if not isinstance(ui, dict):
            errors.append(f"{name}: invalid agents/openai.yaml")
            return
        interface = ui.get("interface", {})
        if not isinstance(interface, dict):
            errors.append(f"{name}: missing interface section in agents/openai.yaml")
            return
        if "$" + name not in str(interface.get("default_prompt", "")):
            errors.append(f"{name}: default_prompt must name the skill")
        if not 25 <= len(str(interface.get("short_description", ""))) <= 64:
            errors.append(f"{name}: short_description must be 25-64 characters")
    except Exception as exc:
        errors.append(f"{name}: {exc}")


def structure(context):
    root = context.project / ".codex"
    repo_mode = getattr(context, "repo_mode", "framework")
    errors: list[str] = []
    warnings: list[str] = []
    all_known_skills = set(CORE_SKILLS) | set(FRAMEWORK_ONLY_SKILLS)

    discovered = sorted(path.parent.name for path in (root / "skills").glob("*/SKILL.md"))
    discovered_set = set(discovered)

    missing_core = [name for name in CORE_SKILLS if name not in discovered_set]
    if missing_core:
        errors.append(f"Missing core skills: {missing_core}")
    unknown_skills = sorted(discovered_set - all_known_skills)
    if unknown_skills:
        errors.append(f"Unexpected unmaintained skills: {unknown_skills}")

    if repo_mode == "framework":
        missing_fw = [name for name in FRAMEWORK_ONLY_SKILLS if name not in discovered_set]
        if missing_fw:
            errors.append(f"Missing framework-only skills in framework mode: {missing_fw}")
    else:
        for name in FRAMEWORK_ONLY_SKILLS:
            if name in discovered_set:
                warnings.append(f"Project mode: framework-only skill '{name}' is still present (non-blocking).")

    skills_to_validate = list(CORE_SKILLS)
    if repo_mode == "framework":
        skills_to_validate.extend(FRAMEWORK_ONLY_SKILLS)

    for name in skills_to_validate:
        directory = root / "skills" / name
        skill_md = directory / "SKILL.md"
        if not skill_md.is_file():
            continue
        text = skill_md.read_text(encoding="utf-8-sig")
        sections = text.split("---", 2)
        try:
            metadata = _load_yaml(sections[1]) if len(sections) == 3 and not sections[0].strip() else None
            if not isinstance(metadata, dict) or metadata.get("name") != name or not metadata.get("description"):
                errors.append(f"{name}: missing or invalid frontmatter")
        except Exception as exc:
            errors.append(f"{name}: {exc}")

        openai_yaml = directory / "agents" / "openai.yaml"
        if name in CORE_SKILLS:
            if not openai_yaml.is_file():
                errors.append(f"{name}: missing agents/openai.yaml")
            else:
                _validate_openai_yaml(name, openai_yaml, errors)
        else:
            if openai_yaml.is_file():
                _validate_openai_yaml(name, openai_yaml, errors)
            else:
                warnings.append(f"{name}: optional agents/openai.yaml is missing (non-blocking for framework-only skill).")

    docs: list[Path] = []
    for name in skills_to_validate:
        skill_dir = root / "skills" / name
        if skill_dir.is_dir():
            docs.extend(sorted(skill_dir.rglob("*.md")))
    docs.append(context.project / "AGENTS.md")
    if repo_mode == "framework":
        docs.extend([
            context.repo / "AGENTS.md",
            context.repo / "Books" / "AI-Development-Workflow.md",
            context.repo / "README.md",
        ])

    banned = re.compile(r"/opsx:|\.claude/|mcp-tools\.md|mcp-visual\.md|manage_script|manage_scene|"
                        r"mcp__unity|unity-mcp-orchestrator|openspec/(?:specs|changes)|openspec (?:init|apply)")
    machine_path = re.compile(r"(?:[A-Za-z]:[\\/](?:Users|WorkSpace)[\\/]|/Users/[^/]+/)")

    for path in docs:
        if not path.is_file():
            errors.append(f"Missing document: {path}")
            continue
        is_parent_legacy = path == context.repo / "Books" / "AI-Development-Workflow.md"
        bucket = warnings if is_parent_legacy else errors
        text = path.read_text(encoding="utf-8-sig")
        if path.name == "README.md" and path.parent == context.repo:
            # Only this task's workflow section; unrelated legacy product links are out of scope.
            match = re.search(r"^## .*AI.*(?:\n.*)*", text, re.M)
            text = match[0].split("\n## ", 1)[0] if match else ""
            if not text or ("AGENTS.md" not in text and "CLAUDE.md" not in text):
                errors.append("README workflow entry is missing")
        if banned.search(text):
            bucket.append(f"Retired workflow dependency in {path}")
        if machine_path.search(text) or re.search(r"\bsk-[A-Za-z0-9_-]{20,}", text):
            bucket.append(f"Machine-specific path or credential in {path}")
        for target in _iter_markdown_targets(text):
            parts = urlsplit(target)
            if parts.scheme or target.startswith("#") or not parts.path:
                continue
            destination = (path.parent / unquote(parts.path)).resolve()
            if repo_mode == "project":
                try:
                    destination.relative_to(context.project.resolve())
                except ValueError:
                    continue
            if not destination.exists():
                bucket.append(f"Broken reference: {path} -> {target}")

    for obsolete in ("AGENT.md", "openspec"):
        target = context.project / obsolete
        if target.is_file() or (target.is_dir() and any(path.is_file() for path in target.rglob("*"))):
            errors.append(f"Retired entry still exists: {obsolete}")

    # Behavior scenarios are evidence requirements, not regex-based model grading.
    from .core import read_json
    cases = read_json(root / "evals" / "scenarios.json")
    ids = [case["id"] for case in cases["cases"]]
    if len(ids) != len(set(ids)):
        errors.append("Duplicate behavior scenario ids")
    for case in cases["cases"]:
        if not case.get("checks") or any(skill not in all_known_skills for skill in case["skills"]):
            errors.append(f"Invalid behavior scenario: {case['id']}")

    if errors:
        raise WorkflowError("\n".join(errors))
    parser_backend = "pyyaml+markdown_it" if (
        importlib.util.find_spec("yaml") is not None and importlib.util.find_spec("markdown_it") is not None
    ) else "stdlib-fallback"
    return {
        "repoMode": repo_mode,
        "skills": discovered,
        "documents": len(docs),
        "behaviorScenarios": len(ids),
        "warnings": warnings,
        "parserBackend": parser_backend,
    }

def solution_inputs(context):
    projects = re.findall(r'Project\("[^"]+"\)\s*=\s*"[^"]+",\s*"([^"]+\.csproj)"',
                          context.solution.read_text(encoding="utf-8-sig"))
    if not projects:
        blocked("Solution contains no C# projects.")
    sources = set()
    for name in projects:
        path = context.solution.parent / name.replace("\\", "/")
        if not path.is_file():
            blocked(f"Generated project missing: {name}")
        for item in ET.parse(path).getroot().iter():
            if item.tag.rsplit("}", 1)[-1] == "Compile" and item.get("Include"):
                sources.add((path.parent / item.get("Include").replace("\\", "/")).resolve())
    missing = [str(path.relative_to(context.project)) for path in (context.project / "Assets").rglob("*.cs")
               if path.resolve() not in sources]
    if missing:
        blocked("Sources absent from the generated solution; regenerate in Unity or obtain explicit platform "
                "validation for excluded sources: " + ", ".join(missing[:30]))
    return {"projects": len(projects), "sources": len(sources)}


def unit_tests(run):
    result = run.execute(
        [sys.executable, "-m", "unittest", "discover", "-s", run.context.project / ".codex" / "tests",
         "-p", "test_*.py", "-v"], timeout=180,
    )
    require_success(result, "Workflow unit tests")
    output = result.stdout + result.stderr
    match = re.search(r"Ran (\d+) tests?", output)
    if not match or int(match[1]) == 0 or re.search(r"OK \(skipped=", output):
        raise WorkflowError("Unit suite ran no tests or skipped coverage; inspect its output.")
    return {"tests": int(match[1]), "runner": "unittest"}


def build(run):
    if not shutil.which("dotnet"):
        blocked(".NET SDK is missing.")
    if not run.context.solution.is_file():
        blocked("UnityProject.sln is missing. Regenerate project files in this Unity Editor; do not synthesize a solution.")
    inputs = solution_inputs(run.context)
    result = run.execute(["dotnet", "build", run.context.solution, "--nologo", "-v:q", "-clp:ErrorsOnly"], timeout=300)
    require_success(result, "Full solution build")
    return {"solution": str(run.context.solution), "inputs": inputs, "output": result.stdout}


def doctor(run):
    context = run.context
    backend = detect_unity_backend(context)

    def tools():
        from .core import read_json
        version_path = context.project / "ProjectSettings" / "ProjectVersion.txt"
        version_text = version_path.read_text(encoding="utf-8-sig").strip() if version_path.is_file() else ""
        if not context.solution.is_file():
            blocked("Generated solution UnityProject.sln is missing; regenerate project files in Unity Editor.")
        required_tools = ["dotnet"]
        if context.vcs_type in ("git", "svn"):
            required_tools.append(context.vcs_type)
        missing = [name for name in required_tools if not shutil.which(name)]
        if missing:
            blocked("Required tools missing: " + ", ".join(missing))
        dotnet = require_success(run.execute(["dotnet", "--version"], timeout=15), ".NET version").strip()
        info = {
            "backend": backend,
            "repoMode": context.repo_mode,
            "vcsType": context.vcs_type,
            "python": sys.version,
            "dotnet": shutil.which("dotnet"),
            "dotnetVersion": dotnet,
            "vcs": shutil.which(context.vcs_type) if context.vcs_type in ("git", "svn") else None,
            "unityVersion": context.unity_version,
            "unityVersionRaw": version_text,
            "solution": str(context.solution),
            "optionalDependencies": {
                name: importlib.util.find_spec(name) is not None
                for name in ("yaml", "markdown_it", "openpyxl", "playwright")
            },
        }
        if backend == "pipeline":
            package = read_json(context.project / "Packages" / "com.unity.pipeline" / "package.json")
            if not context.cli.is_file():
                blocked(f"Unity 6 Pipeline CLI missing: {context.cli}")
            result = run.execute([context.cli, "--version"], timeout=15)
            require_success(result, "CLI version")
            info["pipeline"] = package["version"]
            info["cli"] = result.stdout.strip()
        else:
            exe = find_unity_executable(context)
            info["unityExe"] = str(exe) if exe else None
            info["unityLockfile"] = has_unity_lockfile(context.project)
        return info

    run.step("environment", tools)
    if backend == "pipeline":
        run.step("editor-connection", Unity(run).ready)
    else:
        def batchmode_readiness():
            exe = find_unity_executable(context)
            if exe is None:
                blocked(
                    f"Unity {context.unity_version or 'Editor'} executable not found in Unity Hub/PATH; "
                    "pass --unity-exe or set UNITY_EDITOR_EXE."
                )
            locked = has_unity_lockfile(context.project)
            payload = {
                "backend": "batchmode",
                "unityExe": str(exe),
                "lockfilePresent": locked,
                "readyForBatchmode": not locked,
            }
            if locked:
                payload["note"] = (
                    "Temp/UnityLockfile exists (Editor is currently open); "
                    "close Editor before running headless batchmode tests or builds."
                )
            return payload

        run.step("batchmode-readiness", batchmode_readiness, required=False)


def summary_docs(context, strict=False, include_wiki=False, archive_candidates_only=False):
    return docs_audit.audit(
        context.project,
        strict=strict,
        include_wiki=include_wiki,
        archive_candidates_only=archive_candidates_only,
        repo_mode=getattr(context, "repo_mode", "auto"),
    )


def verify(run, profile, query, filter_type, timeout, assets, with_luban=False):
    if profile in ("docs", "code", "full"):
        run.step("summary-docs-audit", lambda: summary_docs(run.context))
        run.step("skill-and-document-structure", lambda: structure(run.context))
        run.step("workflow-unit-tests", lambda: unit_tests(run))
    if profile in ("code", "full"):
        if importlib.util.find_spec("workflow_lib.code_audit") is not None:
            from . import code_audit
            run.step("code-audit", lambda: code_audit.audit(run.context))
        if importlib.util.find_spec("workflow_lib.config_audit") is not None:
            from . import config_audit
            run.step("config-audit", lambda: config_audit.audit(run.context))
        run.step("solution-build", lambda: build(run))
    if profile == "full":
        from . import domains, regression
        run.step("browser-regression", lambda: regression.browser(run))
        if with_luban:
            run.step("luban-regression", lambda: regression.luban(run))
            run.step("project-config-validation", lambda: domains.luban_validate(run))
        else:
            run.skip("luban-regression", "Luban disabled by default (pass --with-luban to enable).")
            run.skip("project-config-validation", "Luban disabled by default (pass --with-luban to enable).")
    if profile in ("unity", "full"):
        backend = detect_unity_backend(run.context)
        with project_lock(run.context):
            if backend == "pipeline":
                unity = Unity(run)
                connection = run.step("editor-capabilities", unity.discover)
                if connection["status"] != "passed":
                    for name in ("editor-compilation", "editmode-tests", "playmode-tests"):
                        run.skip(name, "Requires the project Editor connection.", required=True)
                    if assets:
                        run.skip("asset-validation", "Requires the project Editor connection.", required=True)
                    return
                compilation = run.step("editor-compilation", lambda: unity.recompile(timeout))
                if compilation["status"] != "passed":
                    for name in ("editmode-tests", "playmode-tests"):
                        run.skip(name, "Editor compilation did not pass.", required=True)
                    if assets:
                        run.skip("asset-validation", "Editor compilation did not pass.", required=True)
                    return
                if assets:
                    run.step("asset-validation", lambda: unity.query("tengine_validate_assets", {"paths": assets}))
                else:
                    run.skip("asset-validation", "No asset targets supplied; no claim about uninspected assets.")
                for mode in ("editor", "playmode"):
                    run.step(mode + "-tests", lambda mode=mode: unity.tests(mode, query, filter_type, timeout))
            else:
                batch = UnityBatchmode(run)
                readiness = run.step("batchmode-readiness", lambda: {"unityExe": str(batch.ensure_ready())})
                if readiness["status"] != "passed":
                    for name in ("editmode-tests", "playmode-tests"):
                        run.skip(name, "Requires headless Unity batchmode readiness.", required=True)
                    if assets:
                        run.skip("asset-validation", "Requires headless Unity batchmode readiness.", required=True)
                    return
                if assets:
                    if importlib.util.find_spec("workflow_lib.asset_audit") is not None:
                        from . import asset_audit
                        run.step("asset-validation", lambda: asset_audit.audit(run.context, paths=assets))
                    else:
                        run.skip("asset-validation", "Offline asset-audit not installed.", required=False)
                else:
                    run.skip("asset-validation", "No asset targets supplied; no claim about uninspected assets.")
                run.step("editmode-tests", lambda: batch.run_tests("EditMode", query, filter_type, timeout))
                run.step("playmode-tests", lambda: batch.run_tests("PlayMode", query, filter_type, timeout))

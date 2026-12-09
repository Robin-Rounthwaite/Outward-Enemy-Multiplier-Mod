"""Runs the shared test hand-off check (Stop hook) with OCK's settings: a manual test for Robin comes after the
automated tests that can reach the change, and the hand-off says which ran and what they couldn't cover.

Does nothing when the shared toolkit is not on this machine. Toolkit: T:/Agentic Workflow/hooks/project/test_handoff_guard.py
"""
import os
import runpy
import sys

TOOLKIT = "T:/Agentic Workflow"
os.environ["WORKFLOW_CONFIG"] = "T:/OutwardConstructionKit/ops/workflow.config.json"
os.environ["LEDGER_ROOT"] = "T:/OutwardConstructionKit/ops/ledger"
os.environ["PYTHONDONTWRITEBYTECODE"] = "1"
sys.dont_write_bytecode = True
sys.path.insert(0, TOOLKIT)
try:
    runpy.run_path(os.path.join(TOOLKIT, "hooks/project/test_handoff_guard.py"), run_name="__main__")
except FileNotFoundError:
    sys.exit(0)
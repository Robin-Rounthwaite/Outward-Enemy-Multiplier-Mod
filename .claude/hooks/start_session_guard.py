"""Runs the shared start-session guard (an approved task that passes can-start starts without a prompt) with OCK's settings.

Does nothing when the shared toolkit is not on this machine. Toolkit: T:/Agentic Workflow/hooks/project/start_session_guard.py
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
    runpy.run_path(os.path.join(TOOLKIT, "hooks/project/start_session_guard.py"), run_name="__main__")
except FileNotFoundError:
    sys.exit(0)

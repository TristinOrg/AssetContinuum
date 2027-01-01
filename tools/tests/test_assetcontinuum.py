import subprocess
import sys
import unittest
from pathlib import Path

from tools.assetcontinuum_sdk import AssetContinuum, AssetContinuumError
from tools.scenereplay_sdk import SceneReplay, SceneReplayError


class Compatibility(unittest.TestCase):
    def test_sdk(self):
        self.assertIs(AssetContinuum, SceneReplay)
        self.assertIs(AssetContinuumError, SceneReplayError)

    def test_cli(self):
        tools = Path(__file__).resolve().parents[1]
        def help_for(name):
            output = subprocess.check_output([sys.executable, str(tools / name), "--help"])
            return output.replace(name.encode(), b"cli").split()
        self.assertEqual(help_for("scenereplay.py"), help_for("assetcontinuum.py"))

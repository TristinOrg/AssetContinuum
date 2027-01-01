"""Keep SDK classes and exceptions identical across both import names."""
if __package__:
    from .scenereplay_sdk import SceneReplay as AssetContinuum, SceneReplayError as AssetContinuumError
else:
    from scenereplay_sdk import SceneReplay as AssetContinuum, SceneReplayError as AssetContinuumError

__all__ = ["AssetContinuum", "AssetContinuumError"]

"""Regression tests for the Blender spray plane geometry."""
import importlib.util
from pathlib import Path
import unittest

module_path = Path(__file__).resolve().parents[2] / "addon" / "valorant_porting" / "spray_geometry.py"
spec = importlib.util.spec_from_file_location("spray_geometry", module_path)
spray_geometry = importlib.util.module_from_spec(spec)
spec.loader.exec_module(spray_geometry)


class SprayGeometryTests(unittest.TestCase):
    def test_square_is_a_front_facing_unit_plane(self):
        vertices = spray_geometry.spray_plane_vertices(1024, 1024)
        self.assertEqual(vertices, (
            (-0.5, 0.0, -0.5),
            (0.5, 0.0, -0.5),
            (0.5, 0.0, 0.5),
            (-0.5, 0.0, 0.5),
        ))

    def test_aspect_ratio_is_preserved_in_front_view(self):
        vertices = spray_geometry.spray_plane_vertices(1024, 2048)
        self.assertEqual(max(vertex[2] for vertex in vertices) - min(vertex[2] for vertex in vertices), 2)
        self.assertTrue(all(vertex[1] == 0 for vertex in vertices))

    def test_invalid_dimensions_are_rejected(self):
        with self.assertRaises(ValueError):
            spray_geometry.spray_plane_vertices(0, 1024)


if __name__ == "__main__":
    unittest.main()

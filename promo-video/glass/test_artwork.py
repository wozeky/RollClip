"""Check the generated assets before the expensive render."""

import unittest

from artwork import textures


class ArtworkTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.images = textures()

    def test_transparent_brand(self):
        icon = self.images["icon"]
        self.assertEqual(icon.size, (512, 512))
        self.assertEqual(icon.getchannel("A").getextrema(), (0, 255))

    def test_card_geometry(self):
        for i in range(3):
            self.assertEqual(self.images[f"card{i}"].size, (600, 840))
        for key in ("tools", "launcher", "mixer"):
            self.assertGreater(self.images[key].convert("L").getextrema()[1], 235)


if __name__ == "__main__":
    unittest.main()

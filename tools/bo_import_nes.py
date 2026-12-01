"""Convert local FF1–3 Nexus downloads to Battle Options graphics ZIPs."""

import argparse
import io
import json
import re
from pathlib import Path, PurePosixPath
from zipfile import ZIP_DEFLATED, ZipFile

import UnityPy
from PIL import Image
from UnityPy.export.SpriteHelper import get_image

from prkit import games


SOURCES = {
    "ff1": ("FFI Pixel DEmaster by Axel Voss", "finalfantasypixelremaster/mods/36"),
    "ff2": ("FFII Classic Appearance Mod by Marcelo X", "finalfantasy2pixelremaster/mods/1"),
    "ff3": ("FFIII Pixel Demaster by Yoshitsune", "finalfantasy3pixelremaster/mods/65"),
}
ASSETS = "Assets/GameAssets/Serial/Res/"


def sprite_category(address):
    if address.startswith(ASSETS + "Chara/"):
        return "party"
    if address.startswith((ASSETS + "Battle/Monster/", ASSETS + "UI/Common/Library/Thumbnail/")):
        return "enemies"
    return None


class Pack:
    def __init__(self, game):
        self.game = game
        self.sprites = {}
        self.atlases = {}
        self.images = {}
        self.backgrounds = set()

    def image(self, name, image):
        with io.BytesIO() as png:
            image.save(png, format="PNG")
            self.images[name] = png.getvalue()

    def sprite(self, address, frame):
        if address in self.sprites:
            raise ValueError(f"duplicate sprite: {address}")
        self.sprites[address] = frame

    def background(self, name, image):
        if name in self.backgrounds:
            raise ValueError(f"duplicate background: {name}")
        self.backgrounds.add(name)
        self.image(f"g_{name.lower()}.png", image)

    def save(self, output, plugin):
        if not self.sprites or not self.atlases:
            raise ValueError(f"no battle or field art for {self.game}")
        manifest = {"game": self.game, "sprites": self.sprites, "atlases": self.atlases}
        title, page = SOURCES[self.game]
        credits = f"Source artwork: {title}\nhttps://www.nexusmods.com/{page}\n"
        root = f"BepInEx/BattleOptions/nes_art_{self.game}/"
        output.parent.mkdir(parents=True, exist_ok=True)
        with ZipFile(output, "w", compression=ZIP_DEFLATED) as zip_file:
            if plugin:
                zip_file.write(plugin, "BepInEx/plugins/BattleOptions/BattleOptions.PR.dll")
            zip_file.writestr(root + "art.json", json.dumps(manifest, indent=2, sort_keys=True) + "\n")
            zip_file.writestr(root + "credits.txt", credits)
            for name, data in sorted(self.images.items()):
                zip_file.writestr(root + name, data)

        party = sum(sprite_category(address) == "party" for address in self.sprites)
        field = sum(len(frames) for frames in self.atlases.values())
        print(f"{output}: {party} party sprites, {field} field frames in {len(self.atlases)} atlases, "
              f"{len(self.sprites) - party} enemy and bestiary sprites, {len(self.backgrounds)} backgrounds")


def unity_frame(sprite, data, image, png):
    width, height = round(sprite.m_Rect.width), round(sprite.m_Rect.height)
    if image.size != (width, height):
        if data is None:
            raise ValueError(f"unexpected Sprite texture dimensions: {sprite.m_Name} {image.size}")
        # UnityPy extracts the tight atlas crop. Put it back at its offset in the logical frame.
        x, y = round(data.textureRectOffset.x), round(data.textureRectOffset.y)
        if x < 0 or y < 0 or x + image.width > width or y + image.height > height:
            raise ValueError(f"atlas frame outside the logical canvas: {sprite.m_Name}")
        canvas = Image.new("RGBA", (width, height))
        canvas.paste(image, (x, height - y - image.height))
        image = canvas
    border = sprite.m_Border
    frame = {"png": png, "rect": [0, 0, width, height],
             "pivot": [sprite.m_Pivot.x, sprite.m_Pivot.y], "ppu": sprite.m_PixelsToUnits}
    if any((border.x, border.y, border.z, border.w)):
        frame["border"] = [border.x, border.y, border.z, border.w]
    return image, frame


def full_sprite(sprite):
    # Read the logical canvas, including transparent margins outside Unity's tight mesh.
    render_data = sprite.m_RD
    original = get_image(sprite, render_data.texture, render_data.alphaTexture)
    rect = sprite.m_Rect
    x, y, w, h = map(round, (rect.x, rect.y, rect.width, rect.height))
    if x < 0 or y < 0 or x + w > original.width or y + h > original.height:
        raise ValueError(f"sprite rectangle outside the source texture: {sprite.m_Name}")
    return original.crop((x, y, x + w, y + h)).transpose(Image.Transpose.FLIP_TOP_BOTTOM)


def import_bundle(pack, data):
    env = UnityPy.load(data)
    for path, pointer in env.container.items():
        if pointer.type.name != "Sprite" or not path.startswith(ASSETS) or not path.endswith(".png"):
            continue
        address = path.removesuffix(".png")
        sprite = pointer.read()
        if address.startswith(ASSETS + "Battle/Background/"):
            if re.fullmatch(rf"BG_{pack.game.upper()}_\d+", sprite.m_Name):
                data = sprite.m_RD
                image = get_image(sprite, data.texture, data.alphaTexture).transpose(Image.Transpose.FLIP_TOP_BOTTOM)
                pack.background(sprite.m_Name, image)
            continue
        if sprite_category(address) is None:
            continue
        group = PurePosixPath(address).parent.name
        png = f"sprites/{group}/{sprite.m_Name}.png"
        if sprite.m_SpriteAtlas:
            atlas = sprite.m_SpriteAtlas.read()
            render_data = next(value for key, value in atlas.m_RenderDataMap if key == sprite.m_RenderDataKey)
            image, entry = unity_frame(sprite, render_data, sprite.image, png)
            pack.atlases.setdefault(atlas.m_Name, {})[sprite.m_Name] = entry
        else:
            image, entry = unity_frame(sprite, None, full_sprite(sprite), png)
            pack.sprite(address, entry)
        pack.image(png, image)


def import_old_bundles(pack, archive):
    for name in archive.namelist():
        bundle = PurePosixPath(name)
        if bundle.suffix == ".bundle" and "JP Variants" not in bundle.parts:
            import_bundle(pack, archive.read(name))


def loose_frame(pack, archive, stem, address):
    values = dict(line.split(" = ", 1) for line in archive.read(stem + ".spritedata").decode("utf-8-sig").splitlines() if line)
    rect = json.loads(values["Rect"])
    if "TextureOverride" in values:
        texture = values["TextureOverride"].replace("\\", "/").removesuffix(".png")
        stem = stem.removesuffix(address) + texture
    data = archive.read(stem + ".png")
    local = "sprites/" + stem.split(ASSETS, 1)[1] + ".png"
    if local not in pack.images:
        pack.images[local] = data
    with Image.open(io.BytesIO(data)) as image:
        x, y, w, h = rect
        if x < 0 or y < 0 or w <= 0 or h <= 0 or x + w > image.width or y + h > image.height:
            raise ValueError(f"sprite rectangle outside the source PNG: {address}")
        # Magicite's rectangles start at Unity's bottom left. ArtSwap reads top-down rectangles.
        rect[1] = image.height - y - h
    return {"png": local, "rect": rect, "pivot": json.loads(values["Pivot"]),
            "ppu": float(values["PixelsPerUnit"]), "border": json.loads(values["Border"])}


def import_ff3(pack, archive, stock_groups):
    for name in sorted(archive.namelist()):
        if name.startswith("FF3PD/Battle BG/") and name.endswith(".bundle"):
            import_bundle(pack, archive.read(name))
        if ASSETS not in name:
            continue
        prefix, asset = name.split(ASSETS, 1)
        if asset.startswith(("Chara/Battle/", "Battle/Monster/", "UI/Common/Library/Thumbnail/")) and name.endswith(".spritedata"):
            stem = name.removesuffix(".spritedata")
            address = ASSETS + asset.removesuffix(".spritedata")
            pack.sprite(address, loose_frame(pack, archive, stem, address))
        if name.startswith("FF3PD/FF3PD - Map Sprites/") and asset.startswith("Chara/Map/") and name.endswith(".atlas"):
            atlas = PurePosixPath(name).stem
            if atlas.lower() not in stock_groups:
                continue  # The source's added NPC groups require its optional map edits.
            frames = pack.atlases.setdefault(atlas, {})
            for line in archive.read(name).decode("utf-8-sig").splitlines():
                frame, asset_address = line.split(";", 1)
                address = asset_address.replace("\\", "/").removesuffix(".png")
                frames[frame] = loose_frame(pack, archive, prefix + address, address)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", choices=SOURCES)
    parser.add_argument("archive", type=Path, help="the original Nexus download")
    parser.add_argument("output", type=Path, help="the new Battle Options ZIP")
    parser.add_argument("--game-dir", type=Path, help="Steam game folder when autodetection is unavailable (FF3)")
    parser.add_argument("--plugin", type=Path, help="also include the BattleOptions.PR.dll built for this game")
    args = parser.parse_args()
    if args.archive.resolve() == args.output.resolve():
        parser.error("choose an output path separate from the source archive")
    if args.plugin and (not args.plugin.is_file() or args.plugin.resolve() == args.output.resolve()):
        parser.error("--plugin must identify an existing DLL separate from the output ZIP")
    pack = Pack(args.game)
    with ZipFile(args.archive) as archive:
        if args.game == "ff1":
            import_old_bundles(pack, archive)
        elif args.game == "ff2":
            with ZipFile(io.BytesIO(archive.read("FFII - Classic Appearance Mod + Variants + Fonts.zip"))) as variants:
                with ZipFile(io.BytesIO(variants.read("FFII - Classic Appearance Mod.zip"))) as graphics:
                    import_old_bundles(pack, graphics)
        else:
            install = args.game_dir or games.get(args.game).install
            if not install:
                parser.error("FF3 game install not found; use --game-dir to check its field atlas names")
            stock = next(Path(install).glob("*_Data/StreamingAssets/aa/StandaloneWindows64"), None)
            if stock is None:
                parser.error(f"game bundles missing under {install}")
            stock_groups = {path.name.partition("_assets_all_")[0] for path in stock.glob("mo_ff3_*.bundle")}
            import_ff3(pack, archive, stock_groups)
    if bool(pack.backgrounds) != (args.game != "ff2"):
        raise ValueError(f"unexpected background coverage for {args.game}")
    pack.save(args.output, args.plugin)


if __name__ == "__main__":
    main()

namespace HyprNetShell.Rendering;

[Shader("colored.vert", "colored.frag")]
internal sealed partial class ColoredShader;

[Shader("rounded.vert", "rounded.frag")]
internal sealed partial class RoundedShader;

[Shader("textured.vert", "texture.frag")]
internal sealed partial class TextureShader;

[Shader("textured.vert", "svg-texture.frag")]
internal sealed partial class SvgShader;

[Shader("textured.vert", "image-shadow.frag")]
internal sealed partial class ShadowShader;

[Shader("textured.vert", "crystal-sphere.frag")]
internal sealed partial class CrystalShader;

[Shader("textured.vert", "spherical-image.frag")]
internal sealed partial class SphereShader;

[Shader("font.vert", "alpha-texture.frag")]
internal sealed partial class AlphaShader;

[Shader("font.vert", "emoji.frag")]
internal sealed partial class EmojiShader;

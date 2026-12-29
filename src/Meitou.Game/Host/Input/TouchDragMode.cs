namespace Meitou.Game.Host.Input;

/// <summary>
/// What dragging a single finger on the world does (<see cref="TouchInputAdapter.Mode"/>). Taps are clicks and touches that land on the
/// interface are pointer-plus-click in both modes; only a drag that lands on the world differs. The default is the vanilla mouse behaviour
/// the desktop has, so the port behaves as it did before the mode existed until a UI asks otherwise.
/// </summary>
public enum TouchDragMode
{
    /// <summary>
    /// A single-finger drag holds the left button: the game's rubber-band box select, item and slider drags, every mouse tool unchanged.
    /// </summary>
    SelectionDrag,

    /// <summary>
    /// A single-finger drag that lands on the world pans the camera with the pan keys' own step instead of holding the button (a press
    /// that never travels past the adapter's pan-start distance is still a click). The finger drags the world along with it, the touch
    /// convention; the desktop's keys move the camera, which is the same content moving the other way.
    /// </summary>
    CameraDrag,
}

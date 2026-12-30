using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The Vulkan surface of an Android window. Pure Vulkan (the window arrives as an <c>ANativeWindow</c> pointer, so the desktop build compiles
/// this and its tests can see it); only Android's loader offers <c>VK_KHR_android_surface</c> at run time. The Android host passes
/// <see cref="InstanceExtensions"/> and <see cref="Create"/> to <see cref="VulkanDeviceOptions"/>.
/// </summary>
public static class AndroidSurfaceFactory
{
    /// <summary>
    /// The instance extensions a surface needs: <c>VK_KHR_surface</c> is added by <see cref="VulkanDevice"/> itself when
    /// <see cref="VulkanDeviceOptions.CreateSurface"/> is set, and <c>VK_KHR_swapchain</c> is a device extension, enabled with it.
    /// </summary>
    public static readonly string[] InstanceExtensions = ["VK_KHR_android_surface"];

    /// <summary>
    /// Makes the surface of the <c>ANativeWindow</c> whose pointer is <paramref name="anativeWindow"/> (from
    /// <c>ANativeWindow_fromSurface</c>) on an instance created with <see cref="InstanceExtensions"/> enabled; the caller (the device) owns it.
    /// </summary>
    public static unsafe SurfaceKHR Create(Instance instance, nint anativeWindow)
    {
        var vk = Vk.GetApi();
        if (!vk.TryGetInstanceExtension(instance, out KhrAndroidSurface androidSurface))
            throw new VulkanException("the instance was created without VK_KHR_android_surface", Result.ErrorExtensionNotPresent);

        var info = new AndroidSurfaceCreateInfoKHR
        {
            SType = StructureType.AndroidSurfaceCreateInfoKhr,
            Window = (nint*)anativeWindow,
        };

        Result result = androidSurface.CreateAndroidSurface(instance, &info, null, out SurfaceKHR surface);
        if (result != Result.Success) throw new VulkanException($"vkCreateAndroidSurfaceKHR failed: {result}", result);
        return surface;
    }
}

/* Fixture only: exercise a Windows Vulkan loader without running a game. */
#define WIN32_LEAN_AND_MEAN
#define VK_USE_PLATFORM_WIN32_KHR
#include <windows.h>
#include <vulkan/vulkan.h>
#include <stdio.h>
#include <string.h>

#define INSTANCE_FN(name) PFN_##name name = (PFN_##name)get_proc(instance, #name)
#define DEVICE_FN(name) PFN_##name name = (PFN_##name)vkGetDeviceProcAddr(device, #name)
#define CHECK(call) do { \
    VkResult result = (call); \
    if (result != VK_SUCCESS) { fprintf(stderr, "%s: %d\n", #call, result); return 1; } \
} while (0)

int main(void)
{
    if (GetEnvironmentVariableW(L"RHI_TEST_EXISTING_ASI", NULL, 0)) {
        HMODULE input = LoadLibraryW(L"dinput8.dll");
        HMODULE asi = LoadLibraryW(L"Fixture.asi");
        if (!input || !asi || !GetProcAddress(input, "RhiAsiFixtureMarker") || !GetProcAddress(asi, "RhiAsiFixtureMarker")) {
            fputs("expected game-local ASI fixture modules were not loaded\n", stderr);
            return 1;
        }
        puts("asi-fixture=loaded");
    }
    HMODULE loader = LoadLibraryW(L"vulkan-1.dll");
    if (!loader) { fprintf(stderr, "LoadLibrary: %lu\n", GetLastError()); return 1; }
    char path[MAX_PATH] = {0};
    GetModuleFileNameA(loader, path, sizeof(path));
    printf("loader=%s\n", path);
    PFN_vkGetInstanceProcAddr get_proc = (PFN_vkGetInstanceProcAddr)GetProcAddress(loader, "vkGetInstanceProcAddr");
    if (!get_proc) return 1;

    VkInstance instance = VK_NULL_HANDLE;
    INSTANCE_FN(vkEnumerateInstanceLayerProperties);
    INSTANCE_FN(vkCreateInstance);
    if (!vkEnumerateInstanceLayerProperties || !vkCreateInstance) return 1;
    VkLayerProperties layers[128];
    uint32_t count = 128;
    CHECK(vkEnumerateInstanceLayerProperties(&count, layers));
    int reshade = 0;
    for (uint32_t i = 0; i < count; ++i)
        reshade |= strcmp(layers[i].layerName, "VK_LAYER_reshade") == 0;
    printf("reshade-enumerated=%d\n", reshade);
    fflush(stdout);

    const char *extensions[] = { VK_KHR_SURFACE_EXTENSION_NAME, VK_KHR_WIN32_SURFACE_EXTENSION_NAME };
    const VkApplicationInfo app = { .sType = VK_STRUCTURE_TYPE_APPLICATION_INFO,
        .pApplicationName = "RHI Vulkan Fixture", .apiVersion = VK_API_VERSION_1_1 };
    const VkInstanceCreateInfo instance_info = { .sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
        .pApplicationInfo = &app, .enabledExtensionCount = 2, .ppEnabledExtensionNames = extensions };
    CHECK(vkCreateInstance(&instance_info, NULL, &instance));
    puts("instance=created");
    // Inspect after loader initialization; never preload or replace DXGI.
    HMODULE dxgi = GetModuleHandleW(L"dxgi.dll");
    printf("dxgi-factory=%s\n", dxgi && GetProcAddress(dxgi, "CreateDXGIFactory1") ? "present" : "missing");
    fflush(stdout);
    INSTANCE_FN(vkDestroyInstance);
    INSTANCE_FN(vkCreateWin32SurfaceKHR);
    INSTANCE_FN(vkDestroySurfaceKHR);
    INSTANCE_FN(vkEnumeratePhysicalDevices);
    INSTANCE_FN(vkGetPhysicalDeviceQueueFamilyProperties);
    INSTANCE_FN(vkGetPhysicalDeviceSurfaceSupportKHR);
    INSTANCE_FN(vkGetPhysicalDeviceSurfaceCapabilitiesKHR);
    INSTANCE_FN(vkGetPhysicalDeviceSurfaceFormatsKHR);
    INSTANCE_FN(vkCreateDevice);
    INSTANCE_FN(vkGetDeviceProcAddr);
    if (!vkCreateWin32SurfaceKHR || !vkGetPhysicalDeviceSurfaceSupportKHR
        || !vkGetPhysicalDeviceSurfaceCapabilitiesKHR || !vkGetPhysicalDeviceSurfaceFormatsKHR) {
        fputs("missing Windows surface entry points\n", stderr);
        return 1;
    }

    HINSTANCE module = GetModuleHandleW(NULL);
    const WNDCLASSW cls = { .lpfnWndProc = DefWindowProcW, .hInstance = module, .lpszClassName = L"RhiProbe" };
    if (!RegisterClassW(&cls)) { fprintf(stderr, "RegisterClass: %lu\n", GetLastError()); return 1; }
    HWND window = CreateWindowW(cls.lpszClassName, L"RHI Vulkan fixture", WS_OVERLAPPEDWINDOW,
        0, 0, 320, 240, NULL, NULL, module, NULL);
    if (!window) { fprintf(stderr, "CreateWindow: %lu\n", GetLastError()); return 1; }
    ShowWindow(window, SW_SHOWNOACTIVATE);
    VkSurfaceKHR surface;
    const VkWin32SurfaceCreateInfoKHR surface_info = { .sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR,
        .hinstance = module, .hwnd = window };
    CHECK(vkCreateWin32SurfaceKHR(instance, &surface_info, NULL, &surface));
    puts("surface=created");
    fflush(stdout);

    VkPhysicalDevice physical[16];
    count = 16;
    CHECK(vkEnumeratePhysicalDevices(instance, &count, physical));
    if (!count) { fputs("no Vulkan physical device\n", stderr); return 1; }
    VkPhysicalDevice gpu = physical[0];
    VkQueueFamilyProperties families[64];
    count = 64;
    vkGetPhysicalDeviceQueueFamilyProperties(gpu, &count, families);
    uint32_t family;
    for (family = 0; family < count; ++family) {
        VkBool32 present = VK_FALSE;
        CHECK(vkGetPhysicalDeviceSurfaceSupportKHR(gpu, family, surface, &present));
        if (present && (families[family].queueFlags & VK_QUEUE_GRAPHICS_BIT)) break;
    }
    if (family == count) { fputs("no graphics/presentation queue\n", stderr); return 1; }

    const float priority = 1.0f;
    const VkDeviceQueueCreateInfo queue = { .sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
        .queueFamilyIndex = family, .queueCount = 1, .pQueuePriorities = &priority };
    const char *swapchain_extension = VK_KHR_SWAPCHAIN_EXTENSION_NAME;
    const VkDeviceCreateInfo device_info = { .sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
        .queueCreateInfoCount = 1, .pQueueCreateInfos = &queue, .enabledExtensionCount = 1,
        .ppEnabledExtensionNames = &swapchain_extension };
    VkDevice device;
    CHECK(vkCreateDevice(gpu, &device_info, NULL, &device));
    DEVICE_FN(vkDestroyDevice);
    DEVICE_FN(vkCreateSwapchainKHR);
    DEVICE_FN(vkDestroySwapchainKHR);
    if (!vkCreateSwapchainKHR || !vkDestroySwapchainKHR) return 1;

    VkSurfaceCapabilitiesKHR caps;
    CHECK(vkGetPhysicalDeviceSurfaceCapabilitiesKHR(gpu, surface, &caps));
    VkSurfaceFormatKHR formats[64];
    count = 64;
    CHECK(vkGetPhysicalDeviceSurfaceFormatsKHR(gpu, surface, &count, formats));
    if (!count || !(caps.supportedUsageFlags & VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT)) return 1;
    const VkCompositeAlphaFlagBitsKHR alpha = caps.supportedCompositeAlpha & -caps.supportedCompositeAlpha;
    const VkExtent2D extent = caps.currentExtent.width == UINT32_MAX ? caps.minImageExtent : caps.currentExtent;
    const VkSwapchainCreateInfoKHR swap_info = { .sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
        .surface = surface, .minImageCount = caps.minImageCount,
        .imageFormat = formats[0].format == VK_FORMAT_UNDEFINED ? VK_FORMAT_B8G8R8A8_UNORM : formats[0].format,
        .imageColorSpace = formats[0].colorSpace, .imageExtent = extent, .imageArrayLayers = 1,
        .imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT, .imageSharingMode = VK_SHARING_MODE_EXCLUSIVE,
        .preTransform = caps.currentTransform, .compositeAlpha = alpha,
        .presentMode = VK_PRESENT_MODE_FIFO_KHR, .clipped = VK_TRUE };
    VkSwapchainKHR swapchain;
    CHECK(vkCreateSwapchainKHR(device, &swap_info, NULL, &swapchain));
    puts("swapchain=created; no frame presented");
    vkDestroySwapchainKHR(device, swapchain, NULL);
    vkDestroyDevice(device, NULL);
    vkDestroySurfaceKHR(instance, surface, NULL);
    vkDestroyInstance(instance, NULL);
    DestroyWindow(window);
    FreeLibrary(loader);
    return 0;
}

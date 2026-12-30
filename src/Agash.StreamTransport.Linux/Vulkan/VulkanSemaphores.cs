using System.Globalization;
using System.Runtime.InteropServices;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>Semaphores shared with other devices and the kernel through file descriptors.</summary>
internal static class VulkanSemaphores
{
    /// <summary>A timeline exported as a DRM syncobj.</summary>
    /// <param name="api">The device's functions.</param>
    /// <param name="syncobj">The syncobj's descriptor, the caller's.</param>
    /// <returns>The timeline.</returns>
    public static VkSemaphore CreateTimeline(VkDeviceApi api, out int syncobj)
    {
        // SAFETY: the chained structures and the descriptor are locals that outlive the calls.
        unsafe
        {
            VkExportSemaphoreCreateInfo export = new()
            {
                handleTypes = VkExternalSemaphoreHandleTypeFlags.OpaqueFD,
            };
            VkSemaphoreTypeCreateInfo type = new()
            {
                pNext = &export,
                semaphoreType = VkSemaphoreType.Timeline,
            };
            VkSemaphoreCreateInfo info = new() { pNext = &type };
            api.vkCreateSemaphore(in info, out VkSemaphore timeline).CheckResult();
            VkSemaphoreGetFdInfoKHR get = new()
            {
                semaphore = timeline,
                handleType = VkExternalSemaphoreHandleTypeFlags.OpaqueFD,
            };
            int fd;
            api.vkGetSemaphoreFdKHR(&get, &fd).CheckResult();
            syncobj = fd;
            return timeline;
        }
    }

    /// <summary>A DRM syncobj of someone else's as a timeline of this device.</summary>
    /// <param name="api">The device's functions.</param>
    /// <param name="syncobj">The syncobj's descriptor, which stays the caller's.</param>
    /// <returns>The timeline, to destroy when it is no longer used.</returns>
    public static VkSemaphore ImportTimeline(VkDeviceApi api, int syncobj)
    {
        // The import takes the descriptor it is given, and the frame keeps its own.
        int fd = Libc.Dup(syncobj);
        if (fd < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The frame's syncobj could not be duplicated (errno {Marshal.GetLastPInvokeError()})."
                )
            );
        }

        VkSemaphore semaphore;

        // SAFETY: the chained structure is a local that outlives the call.
        unsafe
        {
            VkSemaphoreTypeCreateInfo type = new() { semaphoreType = VkSemaphoreType.Timeline };
            VkSemaphoreCreateInfo info = new() { pNext = &type };
            VkResult created = api.vkCreateSemaphore(in info, out semaphore);
            if (created != VkResult.Success)
            {
                _ = Libc.Close(fd);
                created.CheckResult();
            }
        }

        Import(
            api,
            semaphore,
            fd,
            VkExternalSemaphoreHandleTypeFlags.OpaqueFD,
            VkSemaphoreImportFlags.None
        );
        return semaphore;
    }

    /// <summary>A sync file as a semaphore to wait on once.</summary>
    /// <param name="api">The device's functions.</param>
    /// <param name="syncFile">The sync file's descriptor, which this takes.</param>
    /// <returns>The semaphore, to destroy after the wait.</returns>
    public static VkSemaphore ImportSyncFile(VkDeviceApi api, int syncFile)
    {
        VkResult created = api.vkCreateSemaphore(out VkSemaphore semaphore);
        if (created != VkResult.Success)
        {
            _ = Libc.Close(syncFile);
            created.CheckResult();
        }

        Import(
            api,
            semaphore,
            syncFile,
            VkExternalSemaphoreHandleTypeFlags.SyncFD,
            VkSemaphoreImportFlags.Temporary
        );
        return semaphore;
    }

    // Vulkan takes the descriptor only when the import succeeds.
    private static void Import(
        VkDeviceApi api,
        VkSemaphore semaphore,
        int fd,
        VkExternalSemaphoreHandleTypeFlags type,
        VkSemaphoreImportFlags flags
    )
    {
        // SAFETY: the structure is a local that outlives the call.
        unsafe
        {
            VkImportSemaphoreFdInfoKHR import = new()
            {
                semaphore = semaphore,
                flags = flags,
                handleType = type,
                fd = fd,
            };
            VkResult result = api.vkImportSemaphoreFdKHR(&import);
            if (result != VkResult.Success)
            {
                _ = Libc.Close(fd);
                api.vkDestroySemaphore(semaphore);
                result.CheckResult();
            }
        }
    }
}

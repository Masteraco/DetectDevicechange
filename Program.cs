using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

class Program
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 5;

    private static readonly Guid USB_GUID = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    static void Main()
    {
        Console.WriteLine("Starting fully verbose USB monitoring...");
        Thread messageThread = new Thread(MessageLoop) { IsBackground = true };
        messageThread.Start();

        Console.WriteLine("Press Enter to exit.");
        Console.ReadLine();
    }

    private static void MessageLoop()
    {
        using var form = new HiddenForm();
        form.Run();
    }

    class HiddenForm : IDisposable
    {
        private IntPtr _windowHandle;
        private WndProc _wndProcDelegate;

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern ushort RegisterClassEx([In] ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr CreateWindowEx(
            int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight, IntPtr hWndParent,
            IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr notificationFilter, uint flags);

        [DllImport("user32.dll")]
        static extern bool GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern bool SetupDiGetDeviceRegistryProperty(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData,
            uint Property, out uint PropertyRegDataType,
            byte[] PropertyBuffer, uint PropertyBufferSize,
            out uint RequiredSize);

        const uint DIGCF_PRESENT = 0x02;
        const uint DIGCF_DEVICEINTERFACE = 0x10;
        const uint SPDRP_FRIENDLYNAME = 0x0000000C;
        const uint SPDRP_HARDWAREID = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int pt_x; public int pt_y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        struct WNDCLASSEX
        {
            public uint cbSize; public uint style; public IntPtr lpfnWndProc;
            public int cbClsExtra; public int cbWndExtra; public IntPtr hInstance;
            public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
            public string lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 255)]
            public string dbcc_name;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        public void Run()
        {
            _wndProcDelegate = new WndProc(WndProcHandler);
            var hInstance = GetModuleHandle(null);

            WNDCLASSEX wndClass = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = hInstance,
                lpszClassName = "HiddenUSBWindow"
            };
            RegisterClassEx(ref wndClass);

            _windowHandle = CreateWindowEx(0, "HiddenUSBWindow", "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

            DEV_BROADCAST_DEVICEINTERFACE dbi = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = Marshal.SizeOf(typeof(DEV_BROADCAST_DEVICEINTERFACE)),
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = USB_GUID
            };
            IntPtr buffer = Marshal.AllocHGlobal(dbi.dbcc_size);
            Marshal.StructureToPtr(dbi, buffer, true);
            RegisterDeviceNotification(_windowHandle, buffer, 0);

            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0))
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private IntPtr WndProcHandler(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_DEVICECHANGE)
            {
                if ((int)wParam == DBT_DEVICEARRIVAL)
                    PrintVerboseDeviceInfo("Inserted");
                else if ((int)wParam == DBT_DEVICEREMOVECOMPLETE)
                    PrintVerboseDeviceInfo("Removed");
            }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void PrintVerboseDeviceInfo(string action)
        {
            // Create a local copy of the GUID to pass by ref
            Guid usbGuidCopy = USB_GUID;

            IntPtr deviceInfoSet = SetupDiGetClassDevs(ref usbGuidCopy, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (deviceInfoSet == IntPtr.Zero) return;

            uint index = 0;
            SP_DEVINFO_DATA devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
            while (SetupDiEnumDeviceInfo(deviceInfoSet, index, ref devInfoData))
            {
                uint regType;
                uint requiredSize;
                byte[] buffer = new byte[512];

                string friendlyName = null;
                if (SetupDiGetDeviceRegistryProperty(deviceInfoSet, ref devInfoData, SPDRP_FRIENDLYNAME, out regType, buffer, (uint)buffer.Length, out requiredSize))
                    friendlyName = Encoding.Unicode.GetString(buffer, 0, (int)requiredSize - 2);

                string hardwareId = null;
                if (SetupDiGetDeviceRegistryProperty(deviceInfoSet, ref devInfoData, SPDRP_HARDWAREID, out regType, buffer, (uint)buffer.Length, out requiredSize))
                    hardwareId = Encoding.Unicode.GetString(buffer, 0, (int)requiredSize - 2);

                Console.WriteLine($"USB {action}:");
                if (!string.IsNullOrEmpty(friendlyName)) Console.WriteLine($"  Friendly Name: {friendlyName}");
                if (!string.IsNullOrEmpty(hardwareId)) Console.WriteLine($"  Hardware ID: {hardwareId}");
                Console.WriteLine("---------------------------");

                index++;
            }
        }

        public void Dispose() { }
    }
}

namespace MAI2
{
    public class Win32
    {
        public static bool getRawInputDeviceCount(out int mouse, out int keyboard, out int hid)
        {
            mouse = keyboard = 1;
            hid = 0;
            return true;
        }
    }
}

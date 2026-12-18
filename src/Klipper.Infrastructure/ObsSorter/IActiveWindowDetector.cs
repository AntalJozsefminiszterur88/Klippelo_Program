namespace Klipper.Infrastructure.ObsSorter;

public interface IActiveWindowDetector
{
    WindowContext GetActiveWindow();

    bool IsFilmPlayerActive(WindowContext activeWindow);
}

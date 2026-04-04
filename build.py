import os
import subprocess
import sys
import shutil
import platform

# --- BEÁLLÍTÁSOK ---
SCRIPT_NEVE = "medal_renamer_v2.py"
EXE_NEVE = "MedalRenamer_Final"
IKON_NEVE = "icon.ico"

def install_pyinstaller():
    print("PyInstaller ellenőrzése...")
    try:
        import PyInstaller
        print("PyInstaller már telepítve van.")
    except ImportError:
        print("PyInstaller nincs telepítve. Telepítés folyamatban...")
        subprocess.check_call([sys.executable, "-m", "pip", "install", "pyinstaller", "--break-system-packages"])

def build_exe():
    if not os.path.exists(SCRIPT_NEVE):
        print(f"HIBA: Nem találom a fájlt: {SCRIPT_NEVE}")
        return

    print(f"Futtatható fájl generálása ebből: {SCRIPT_NEVE}...")
    
    ikon_path = os.path.abspath(IKON_NEVE)
    is_windows = platform.system() == "Windows"
    
    # Kiterjesztés kezelése
    vegleges_nev = EXE_NEVE + (".exe" if is_windows else "")

    # Alap parancs összeállítása
    cmd = [
        "pyinstaller",
        "--noconsole",
        "--onefile",
        "--name", EXE_NEVE,
        "--collect-all", "customtkinter",
    ]

    # Ikon hozzáadása
    if os.path.exists(ikon_path):
        print(f"Ikon fájl megtalálva: {ikon_path}")
        if is_windows:
            cmd.extend(["--icon", ikon_path])
        # Becsomagoljuk az adatfájlok közé is, hogy a program megtalálja
        cmd.extend(["--add-data", f"{ikon_path}{os.pathsep}."])
    else:
        print("FIGYELEM: Nem találtam 'icon.ico' fájlt.")

    cmd.append(SCRIPT_NEVE)

    try:
        # Futtatás
        subprocess.check_call(cmd)
        
        dist_path = os.path.join("dist", EXE_NEVE)
        
        # Linuxon adjunk neki futtatási jogot
        if not is_windows and os.path.exists(dist_path):
            os.chmod(dist_path, 0o755)

        print("\n" + "="*30)
        print("SIKERES GENERÁLÁS!")
        print("="*30)
        print(f"Az elkészült programot itt találod: dist/{vegleges_nev}")
        
        # Takarítás
        if os.path.exists("build"): shutil.rmtree("build")
        spec_file = f"{EXE_NEVE}.spec"
        if os.path.exists(spec_file): os.remove(spec_file)

    except subprocess.CalledProcessError as e:
        print("\nHIBA történt a generálás közben!")
        print(e)

if __name__ == "__main__":
    install_pyinstaller()
    build_exe()
    print("\nKész! Kilépés...")

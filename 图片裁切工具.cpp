// 规则：
//   1. 每张图取“能放下的最大 16:9 区域”，以图片中心为中心（左右或上下对称裁掉多余部分）；
//   2. 裁出来的区域高清缩放到 1920×1080（等比，因为区域本身就是 16:9，所以不会变形）；
//   3. 输出到 <输入文件夹>\new1920\，文件名和扩展名保持不变（jpg 存 jpg，其它存 png），同名覆盖。

#include <windows.h>
#include <objidl.h>      // GDI+ 头文件需要 IStream（别加 WIN32_LEAN_AND_MEAN，会把它裁掉）
#include <gdiplus.h>
#include <shlobj.h>
#include <string>
#include <vector>
#include <algorithm>
#include <cstdio>
#include <cwctype>
#include <io.h>
#include <fcntl.h>

#pragma comment(lib, "gdiplus.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "ole32.lib")

using namespace Gdiplus;

static const int OUT_W = 1920;
static const int OUT_H = 1080;
static const double OUT_ASPECT = 16.0 / 9.0;

static int GetEncoderClsid(const WCHAR* mime, CLSID* clsid)
{
    UINT num = 0, size = 0;
    GetImageEncodersSize(&num, &size);
    if (size == 0) return -1;

    ImageCodecInfo* info = (ImageCodecInfo*)malloc(size);
    if (!info) return -1;

    GetImageEncoders(num, size, info);
    int found = -1;
    for (UINT i = 0; i < num; ++i)
    {
        if (wcscmp(info[i].MimeType, mime) == 0) { *clsid = info[i].Clsid; found = (int)i; break; }
    }
    free(info);
    return found;
}

static bool NaturalLess(const std::wstring& a, const std::wstring& b)
{
    size_t i = 0, j = 0;
    while (i < a.size() && j < b.size())
    {
        if (iswdigit(a[i]) && iswdigit(b[j]))
        {
            long long va = 0, vb = 0;
            while (i < a.size() && iswdigit(a[i])) va = va * 10 + (a[i++] - L'0');
            while (j < b.size() && iswdigit(b[j])) vb = vb * 10 + (b[j++] - L'0');
            if (va != vb) return va < vb;
        }
        else
        {
            wchar_t ca = (wchar_t)towlower(a[i]), cb = (wchar_t)towlower(b[j]);
            if (ca != cb) return ca < cb;
            ++i; ++j;
        }
    }
    return (a.size() - i) < (b.size() - j);
}

static bool HasImageExt(const std::wstring& name)
{
    const wchar_t* exts[] = { L".png", L".jpg", L".jpeg", L".bmp", L".gif", L".tif", L".tiff" };
    size_t dot = name.find_last_of(L'.');
    if (dot == std::wstring::npos) return false;

    std::wstring ext = name.substr(dot);
    for (auto& c : ext) c = (wchar_t)towlower(c);

    for (auto e : exts) if (ext == e) return true;
    return false;
}

static std::wstring DirOf(const std::wstring& path)
{
    size_t p = path.find_last_of(L"\\/");
    return (p == std::wstring::npos) ? std::wstring(L".") : path.substr(0, p);
}

static std::wstring NameOf(const std::wstring& path)
{
    size_t p = path.find_last_of(L"\\/");
    return (p == std::wstring::npos) ? path : path.substr(p + 1);
}

static std::wstring Join(const std::wstring& dir, const std::wstring& name)
{
    if (dir.empty()) return name;
    wchar_t last = dir[dir.size() - 1];
    return dir + ((last == L'\\' || last == L'/') ? L"" : L"\\") + name;
}

static bool Exists(const std::wstring& path)
{
    return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES;
}

static std::wstring ExtLower(const std::wstring& name)
{
    size_t dot = name.find_last_of(L'.');
    if (dot == std::wstring::npos) return L"";
    std::wstring ext = name.substr(dot);
    for (auto& c : ext) c = (wchar_t)towlower(c);
    return ext;
}

static void Popup(const std::wstring& msg)
{
    MessageBoxW(nullptr, msg.c_str(), L"裁切成 16:9", MB_OK | MB_ICONWARNING);
}

static std::wstring DesktopPath()
{
    wchar_t buf[MAX_PATH] = { 0 };
    if (SUCCEEDED(SHGetFolderPathW(nullptr, CSIDL_DESKTOPDIRECTORY, nullptr, SHGFP_TYPE_CURRENT, buf)))
        return std::wstring(buf);
    return std::wstring();
}

static bool PickFolder(const std::wstring& startDir, std::wstring& out)
{
    BROWSEINFOW bi = { 0 };
    wchar_t title[] = L"请选择要处理的图片文件夹";
    wchar_t display[MAX_PATH] = { 0 };
    bi.lpszTitle = title;
    bi.pszDisplayName = display;
    bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_EDITBOX;

    PIDLIST_ABSOLUTE root = nullptr;
    if (!startDir.empty()) root = ILCreateFromPathW(startDir.c_str());
    if (!root)
    {
        wchar_t cwd[MAX_PATH] = { 0 };
        if (GetCurrentDirectoryW(MAX_PATH, cwd)) root = ILCreateFromPathW(cwd);
    }
    bi.pidlRoot = root;

    PIDLIST_ABSOLUTE pidl = SHBrowseForFolderW(&bi);
    if (root) CoTaskMemFree(root);
    if (!pidl) return false;

    wchar_t path[MAX_PATH] = { 0 };
    bool ok = SHGetPathFromIDListW(pidl, path) != FALSE;
    CoTaskMemFree(pidl);
    if (ok) out = path;
    return ok;
}

int wmain(int argc, wchar_t** argv)
{
    SetConsoleOutputCP(CP_UTF8);
    _setmode(_fileno(stdout), _O_U8TEXT);

    wchar_t exePath[MAX_PATH] = { 0 };
    GetModuleFileNameW(nullptr, exePath, MAX_PATH);
    std::wstring exeDir = DirOf(exePath);

    // ---- 选目录：命令行 > 桌面\1 > 手动选 ----
    std::wstring dir;
    if (argc >= 2)
    {
        dir = argv[1];
    }
    else
    {
        std::wstring desk = DesktopPath();
        std::wstring autoDir = desk.empty() ? std::wstring(L"") : Join(desk, L"1");
        if (!autoDir.empty() && Exists(autoDir))
        {
            dir = autoDir;
            wprintf(L"检测到桌面上的 1 文件夹：%s\n", dir.c_str());
        }
        else
        {
            wprintf(L"桌面上没有 1 文件夹，请手动选择…\n");
            CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
            if (!PickFolder(exeDir, dir))
            {
                wprintf(L"已取消。\n");
                return 0;
            }
        }
    }

    if (!Exists(dir))
    {
        Popup(L"目录不存在：" + dir);
        return 1;
    }

    std::wstring outDir = Join(dir, L"new1920");
    if (!Exists(outDir))
    {
        SHCreateDirectoryExW(nullptr, outDir.c_str(), nullptr);
        if (!Exists(outDir))
        {
            Popup(L"建不了输出目录：\n" + outDir);
            return 1;
        }
    }

    // ---- 收集图片（只取本层文件，不递归） ----
    std::vector<std::wstring> files;
    {
        WIN32_FIND_DATAW fd;
        HANDLE h = FindFirstFileW(Join(dir, L"*").c_str(), &fd);
        if (h == INVALID_HANDLE_VALUE)
        {
            Popup(L"打不开目录：" + dir);
            return 1;
        }
        do
        {
            if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) continue;
            std::wstring name = fd.cFileName;
            if (!HasImageExt(name)) continue;
            files.push_back(name);
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }

    if (files.empty())
    {
        Popup(L"目录里没有图片：\n" + dir);
        return 1;
    }

    std::sort(files.begin(), files.end(), NaturalLess);

    GdiplusStartupInput gsi;
    ULONG_PTR token = 0;
    if (GdiplusStartup(&token, &gsi, nullptr) != Ok)
    {
        Popup(L"GDI+ 初始化失败");
        return 1;
    }

    wprintf(L"输入：%s\n输出：%s\n共 %d 张\n", dir.c_str(), outDir.c_str(), (int)files.size());

    int okCount = 0, failCount = 0;

    for (auto& f : files)
    {
        std::wstring full = Join(dir, f);
        Bitmap* src = new Bitmap(full.c_str());
        if (src->GetLastStatus() != Ok)
        {
            wprintf(L"[跳过] %s 读取失败\n", f.c_str());
            delete src;
            ++failCount;
            continue;
        }

        const int w = (int)src->GetWidth();
        const int h = (int)src->GetHeight();
        if (w <= 0 || h <= 0)
        {
            wprintf(L"[跳过] %s 尺寸异常\n", f.c_str());
            delete src;
            ++failCount;
            continue;
        }

        // 正好 1920×1080：不裁不缩不重编码，直接原样复制过去
        if (w == OUT_W && h == OUT_H)
        {
            std::wstring copyTo = Join(outDir, f);
            if (CopyFileW(full.c_str(), copyTo.c_str(), FALSE))
            {
                wprintf(L"[原样] %s  已经是 1920x1080，直接复制，未重编码\n", f.c_str());
                ++okCount;
            }
            else
            {
                wprintf(L"[失败] %s 复制出错 %lu\n", f.c_str(), GetLastError());
                ++failCount;
            }
            delete src;
            continue;
        }

        // 最大的居中 16:9 区域
        double a = (double)w / (double)h;
        int cw, ch;
        if (a > OUT_ASPECT) { ch = h; cw = (int)(h * OUT_ASPECT + 0.5); if (cw > w) cw = w; }
        else { cw = w; ch = (int)(w / OUT_ASPECT + 0.5); if (ch > h) ch = h; }
        int cx = (w - cw) / 2;
        int cy = (h - ch) / 2;

        Bitmap* bmp = new Bitmap(OUT_W, OUT_H, PixelFormat32bppARGB);
        Graphics* g = Graphics::FromImage(bmp);
        g->SetInterpolationMode(InterpolationModeHighQualityBicubic);
        g->SetPixelOffsetMode(PixelOffsetModeHighQuality);
        g->SetCompositingQuality(CompositingQualityHighQuality);
        g->SetSmoothingMode(SmoothingModeHighQuality);
        g->Clear(Color(255, 0, 0, 0));   // 不透明黑底，避免缩放边缘出现半透明像素

        // 直接从原图上取那块区域，缩放到 1920×1080
        g->DrawImage(src, Rect(0, 0, OUT_W, OUT_H), cx, cy, cw, ch, UnitPixel);
        g->Flush();

        std::wstring ext = ExtLower(f);
        std::wstring outPath = Join(outDir, f);
        CLSID clsid;
        Status st;
        bool asJpg = (ext == L".jpg" || ext == L".jpeg");

        if (asJpg)
        {
            if (GetEncoderClsid(L"image/jpeg", &clsid) < 0) { Popup(L"找不到 JPEG 编码器"); st = GenericError; }
            else
            {
                LONG quality = 95;
                EncoderParameter p;
                p.Guid = EncoderQuality;
                p.NumberOfValues = 1;
                p.Type = EncoderParameterValueTypeLong;
                p.Value = &quality;
                EncoderParameters ep;
                ep.Count = 1;
                ep.Parameter[0] = p;
                st = bmp->Save(outPath.c_str(), &clsid, &ep);
            }
        }
        else
        {
            // png/bmp/gif/tif 统一存 PNG（避免 bmp 那种不压缩的大文件）
            std::wstring pngPath = outPath;
            size_t dot = pngPath.find_last_of(L'.');
            if (dot != std::wstring::npos) pngPath = pngPath.substr(0, dot) + L".png";
            if (GetEncoderClsid(L"image/png", &clsid) < 0) { Popup(L"找不到 PNG 编码器"); st = GenericError; }
            else st = bmp->Save(pngPath.c_str(), &clsid, nullptr);
            outPath = pngPath;
        }

        if (st == Ok)
        {
            wprintf(L"[OK]   %s  %dx%d 裁 %dx%d@(%d,%d) -> 1920x1080\n",
                    f.c_str(), w, h, cw, ch, cx, cy);
            ++okCount;
        }
        else
        {
            wprintf(L"[失败] %s 保存出错 %d\n", f.c_str(), (int)st);
            ++failCount;
        }

        delete g;
        delete bmp;
        delete src;
    }

    GdiplusShutdown(token);
    wprintf(L"完成：成功 %d 张，失败 %d 张\n", okCount, failCount);
    return (okCount > 0) ? 0 : 1;
}

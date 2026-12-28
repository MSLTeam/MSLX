using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;
using Avalonia.Input.Platform;

namespace MSLX.Desktop.Utils
{
    internal class StringHelper
    {
        /// <summary>
        /// 生成指定长度的随机字符串（可选前缀）
        /// </summary>
        /// <param name="length">随机字符串长度</param>
        /// <param name="prefix">可选前缀（默认无）</param>
        public static string GenerateRandomString(int length, string? prefix = null)
        {
            if (length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length), T("长度不能为负数"));
            }

            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            var randomString = RandomNumberGenerator.GetString(chars, length);

            return (prefix ?? "") + randomString;
        }

        public static async void CopyToClipboard(string text)
        {
            var appLifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (appLifetime != null)
            {
                var mainWindow = appLifetime.MainWindow as Avalonia.Controls.Window;
                if (mainWindow != null)
                {
                    var topLevel = Avalonia.Controls.TopLevel.GetTopLevel(mainWindow);
                    var clipboard = topLevel?.Clipboard;
                    if (clipboard != null)
                        await clipboard.SetTextAsync(text);
                }
            }
        }
    }
}

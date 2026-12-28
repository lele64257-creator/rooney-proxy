use anyhow::{bail, Result};
use serde::{Deserialize, Serialize};
use std::{
    path::Path,
    process::{Child, Command},
};

pub fn command(program: impl AsRef<std::ffi::OsStr>) -> Command {
    let mut c = Command::new(program);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        c.creation_flags(0x08000000);
    }
    c
}
#[derive(Clone, Serialize, Deserialize, PartialEq)]
struct ProxyValues {
    enable: Option<u32>,
    server: Option<String>,
    bypass: Option<String>,
}
#[derive(Serialize, Deserialize)]
struct Snapshot {
    previous: ProxyValues,
    expected: ProxyValues,
    owner: String,
    arming: bool,
}
#[cfg(windows)]
fn key() -> Result<winreg::RegKey> {
    Ok(
        winreg::RegKey::predef(winreg::enums::HKEY_CURRENT_USER).open_subkey_with_flags(
            r"Software\Microsoft\Windows\CurrentVersion\Internet Settings",
            winreg::enums::KEY_READ | winreg::enums::KEY_WRITE,
        )?,
    )
}
#[cfg(windows)]
fn read() -> Result<ProxyValues> {
    let k = key()?;
    Ok(ProxyValues {
        enable: k.get_value("ProxyEnable").ok(),
        server: k.get_value("ProxyServer").ok(),
        bypass: k.get_value("ProxyOverride").ok(),
    })
}
#[cfg(windows)]
fn write(v: &ProxyValues) -> Result<()> {
    let k = key()?;
    if let Some(n) = v.enable {
        k.set_value("ProxyEnable", &n)?
    } else {
        let _ = k.delete_value("ProxyEnable");
    }
    if let Some(n) = &v.server {
        k.set_value("ProxyServer", n)?
    } else {
        let _ = k.delete_value("ProxyServer");
    }
    if let Some(n) = &v.bypass {
        k.set_value("ProxyOverride", n)?
    } else {
        let _ = k.delete_value("ProxyOverride");
    }
    unsafe {
        use windows_sys::Win32::Networking::WinInet::InternetSetOptionW;
        InternetSetOptionW(std::ptr::null_mut(), 39, std::ptr::null_mut(), 0);
        InternetSetOptionW(std::ptr::null_mut(), 37, std::ptr::null_mut(), 0);
    }
    Ok(())
}
pub fn restore_proxy(owner: Option<&str>) -> Result<()> {
    #[cfg(windows)]
    {
        if let Ok(saved) = crate::storage::load::<Snapshot>("proxy-owner") {
            if owner.is_some_and(|o| o != saved.owner) {
                return Ok(());
            }
            // Do not overwrite another application's proxy configuration.
            let current = read()?;
            if current == saved.expected
                || (saved.arming && transition(&current, &saved.previous, &saved.expected))
            {
                write(&saved.previous)?;
            }
            crate::storage::clear("proxy-owner");
        }
    }
    let _ = owner;
    Ok(())
}
pub fn enable_proxy(port: u16) -> Result<()> {
    #[cfg(windows)]
    {
        let previous = if let Ok(old) = crate::storage::load::<Snapshot>("proxy-owner") {
            if read()? == old.expected {
                old.previous
            } else {
                read()?
            }
        } else {
            read()?
        };
        let owner = format!("{:032x}", rand::random::<u128>());
        let expected=ProxyValues{enable:Some(1),server:Some(format!("http=127.0.0.1:{port};https=127.0.0.1:{port}")),bypass:Some("<local>;localhost;127.*;10.*;192.168.*;172.16.*;172.17.*;172.18.*;172.19.*;172.2?.*;172.30.*;172.31.*;[::1]".into())};
        crate::storage::save(
            "proxy-owner",
            &Snapshot {
                previous: previous.clone(),
                expected: expected.clone(),
                owner: owner.clone(),
                arming: true,
            },
        )?;
        let stamp =
            process_stamp(unsafe { windows_sys::Win32::System::Threading::GetCurrentProcess() })?;
        command(std::env::current_exe()?)
            .args([
                "--proxy-guard",
                &std::process::id().to_string(),
                &stamp.to_string(),
                &owner,
            ])
            .spawn()?;
        if let Err(e) = write(&expected) {
            let _ = restore_proxy(Some(&owner));
            return Err(e);
        }
        crate::storage::save(
            "proxy-owner",
            &Snapshot {
                previous,
                expected,
                owner,
                arming: false,
            },
        )?;
        return Ok(());
    }
    #[cfg(not(windows))]
    {
        let _ = port;
        bail!("此版本的系统代理和 TUN 只支持 Windows")
    }
}
#[cfg(windows)]
fn process_stamp(handle: windows_sys::Win32::Foundation::HANDLE) -> Result<u64> {
    use windows_sys::Win32::{Foundation::FILETIME, System::Threading::GetProcessTimes};
    let mut a = FILETIME {
        dwLowDateTime: 0,
        dwHighDateTime: 0,
    };
    let (mut b, mut c, mut d) = (a, a, a);
    if unsafe { GetProcessTimes(handle, &mut a, &mut b, &mut c, &mut d) } == 0 {
        bail!("无法读取进程身份")
    }
    Ok((a.dwHighDateTime as u64) << 32 | a.dwLowDateTime as u64)
}
pub fn guard_mode(args: &[String]) -> bool {
    if args.first().map(String::as_str) != Some("--proxy-guard") {
        return false;
    }
    #[cfg(windows)]
    {
        use windows_sys::Win32::{
            Foundation::CloseHandle,
            System::Threading::{
                OpenProcess, WaitForSingleObject, PROCESS_QUERY_LIMITED_INFORMATION,
                PROCESS_SYNCHRONIZE,
            },
        };
        if args.len() != 4 {
            return true;
        }
        let pid = args[1].parse::<u32>().unwrap_or(0);
        let stamp = args[2].parse::<u64>().unwrap_or(0);
        let h = unsafe {
            OpenProcess(
                PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                0,
                pid,
            )
        };
        if !h.is_null() {
            if process_stamp(h).ok() == Some(stamp) {
                loop {
                    if unsafe { WaitForSingleObject(h, 500) } != 258 {
                        break;
                    }
                    match crate::storage::load::<Snapshot>("proxy-owner") {
                        Ok(saved) if saved.owner == args[3] => {}
                        _ => {
                            unsafe {
                                CloseHandle(h);
                            }
                            return true;
                        }
                    }
                }
            }
            unsafe {
                CloseHandle(h);
            }
        }
        let _ = restore_proxy(Some(&args[3]));
    }
    true
}
pub fn is_admin() -> bool {
    #[cfg(windows)]
    {
        unsafe { windows_sys::Win32::UI::Shell::IsUserAnAdmin() != 0 }
    }
    #[cfg(not(windows))]
    {
        false
    }
}
pub fn startup(enabled: bool, silent: bool) -> Result<()> {
    #[cfg(windows)]
    {
        let k = winreg::RegKey::predef(winreg::enums::HKEY_CURRENT_USER).open_subkey_with_flags(
            r"Software\Microsoft\Windows\CurrentVersion\Run",
            winreg::enums::KEY_WRITE,
        )?;
        if enabled {
            let args = if silent { " --silent" } else { "" };
            k.set_value(
                "RooneyProxyNative",
                &format!("\"{}\"{args}", std::env::current_exe()?.display()),
            )?;
        } else {
            let _ = k.delete_value("RooneyProxyNative");
        }
    }
    let _ = (enabled, silent);
    Ok(())
}
pub struct Job {
    #[cfg(windows)]
    handle: windows_sys::Win32::Foundation::HANDLE,
}
#[cfg(windows)]
unsafe impl Send for Job {}
impl Job {
    pub fn new() -> Result<Self> {
        #[cfg(windows)]
        unsafe {
            use windows_sys::Win32::System::JobObjects::*;
            let handle = CreateJobObjectW(std::ptr::null(), std::ptr::null());
            if handle.is_null() {
                bail!("无法创建内核进程保护")
            }
            let mut info: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = std::mem::zeroed();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if SetInformationJobObject(
                handle,
                JobObjectExtendedLimitInformation,
                &info as *const _ as *const _,
                std::mem::size_of_val(&info) as u32,
            ) == 0
            {
                windows_sys::Win32::Foundation::CloseHandle(handle);
                bail!("无法启用内核退出保护")
            }
            Ok(Self { handle })
        }
        #[cfg(not(windows))]
        Ok(Self {})
    }
    pub fn assign(&self, child: &Child) -> Result<()> {
        #[cfg(windows)]
        {
            use std::os::windows::io::AsRawHandle;
            if unsafe {
                windows_sys::Win32::System::JobObjects::AssignProcessToJobObject(
                    self.handle,
                    child.as_raw_handle() as _,
                )
            } == 0
            {
                bail!("无法绑定内核进程生命周期")
            }
        }
        let _ = child;
        Ok(())
    }
}
impl Drop for Job {
    fn drop(&mut self) {
        #[cfg(windows)]
        unsafe {
            windows_sys::Win32::Foundation::CloseHandle(self.handle);
        }
    }
}

pub struct Instance {
    #[cfg(windows)]
    handle: windows_sys::Win32::Foundation::HANDLE,
}
impl Instance {
    pub fn acquire() -> Result<Self> {
        #[cfg(windows)]
        unsafe {
            use windows_sys::Win32::{
                Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS},
                System::Threading::CreateMutexW,
            };
            let name: Vec<u16> = "Local\\RooneyProxyUI"
                .encode_utf16()
                .chain(Some(0))
                .collect();
            let handle = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
            if handle.is_null() {
                bail!("无法创建客户端实例锁")
            }
            if GetLastError() == ERROR_ALREADY_EXISTS {
                CloseHandle(handle);
                bail!("客户端已经运行，请从托盘打开；升级前请先退出旧客户端")
            };
            return Ok(Self { handle });
        }
        #[cfg(not(windows))]
        Ok(Self {})
    }
}
impl Drop for Instance {
    fn drop(&mut self) {
        #[cfg(windows)]
        unsafe {
            windows_sys::Win32::Foundation::CloseHandle(self.handle);
        }
    }
}

pub fn launch_installer(path: &Path) -> Result<()> {
    #[cfg(windows)]
    {
        Command::new(path).spawn()?;
        Ok(())
    }
    #[cfg(not(windows))]
    {
        let _ = path;
        bail!("Windows 安装包只能在 Windows 运行")
    }
}

fn transition(current: &ProxyValues, old: &ProxyValues, new: &ProxyValues) -> bool {
    (current.enable == old.enable || current.enable == new.enable)
        && (current.server == old.server || current.server == new.server)
        && (current.bypass == old.bypass || current.bypass == new.bypass)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn proxy_restore_ownership() {
        let old = ProxyValues {
            enable: Some(0),
            server: None,
            bypass: None,
        };
        let new = ProxyValues {
            enable: Some(1),
            server: Some("http=127.0.0.1:7897".into()),
            bypass: Some("<local>".into()),
        };
        let mut partial = old.clone();
        partial.enable = Some(1);
        assert!(transition(&partial, &old, &new));
        partial.server = Some("another-app:8080".into());
        assert!(!transition(&partial, &old, &new));
    }
}

pub fn tun_up() -> bool {
    #[cfg(windows)]
    unsafe {
        use windows_sys::Win32::NetworkManagement::{
            IpHelper::{FreeMibTable, GetIfTable2, MIB_IF_TABLE2},
            Ndis::IfOperStatusUp,
        };
        let mut table: *mut MIB_IF_TABLE2 = std::ptr::null_mut();
        if GetIfTable2(&mut table) != 0 || table.is_null() {
            return false;
        }
        let found =
            std::slice::from_raw_parts((*table).Table.as_ptr(), (*table).NumEntries as usize)
                .iter()
                .any(|row| {
                    let len = row
                        .Alias
                        .iter()
                        .position(|c| *c == 0)
                        .unwrap_or(row.Alias.len());
                    String::from_utf16_lossy(&row.Alias[..len]) == "RooneyProxy"
                        && row.OperStatus == IfOperStatusUp
                });
        FreeMibTable(table.cast());
        found
    }
    #[cfg(not(windows))]
    false
}

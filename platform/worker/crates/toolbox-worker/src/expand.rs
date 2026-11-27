//! Expand tham số của một `JobDispatch` thành command line (plan §6.3): chống injection và path guard.
//!
//! Mỗi phần tử `args` là literal hoặc đúng nguyên `{name}`; giá trị param không bao giờ bị nội suy vào chuỗi,
//! và luôn là **một** phần tử argv riêng (không qua shell).

use crate::actions::{whole_placeholder, ActionDef, ActionSet, ParamDef, ParamKind};
use regex::Regex;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use worker_protocol::v1::{Param, RejectReason};

/// Lý do từ chối một dispatch (ánh xạ 1-1 sang `JobRejected`).
#[derive(Debug)]
pub struct Rejection {
    pub reason: RejectReason,
    pub detail: String,
}

impl Rejection {
    fn new(reason: RejectReason, detail: impl Into<String>) -> Self {
        Self { reason, detail: detail.into() }
    }
    fn invalid(detail: impl Into<String>) -> Self {
        Self::new(RejectReason::InvalidParams, detail)
    }
    fn outside(detail: impl Into<String>) -> Self {
        Self::new(RejectReason::PathOutsideRoot, detail)
    }
}

/// Kết quả expand: sẵn sàng spawn.
#[derive(Debug)]
pub struct Expanded {
    pub exe: PathBuf,
    pub args: Vec<String>,
    pub cwd: PathBuf,
}

/// Tìm action theo id + version. Id lạ → `UNKNOWN_ACTION`; có id nhưng sai version → `UNSUPPORTED_VERSION`.
pub fn resolve<'a>(set: &'a ActionSet, id: &str, version: u32) -> Result<&'a ActionDef, Rejection> {
    let mut any = false;
    for a in &set.actions {
        if a.id == id {
            any = true;
            if a.version == version {
                return Ok(a);
            }
        }
    }
    if any {
        Err(Rejection::new(RejectReason::UnsupportedVersion, format!("action {id} has no version {version}")))
    } else {
        Err(Rejection::new(RejectReason::UnknownAction, format!("action {id} is not in the allowlist")))
    }
}

enum Value {
    Text(String),
    Flag(bool),
    Path(PathBuf, String),
}

pub fn expand(set: &ActionSet, def: &ActionDef, params: &[Param]) -> Result<Expanded, Rejection> {
    let mut given: HashMap<&str, &str> = HashMap::new();
    for p in params {
        if given.insert(p.name.as_str(), p.value.as_str()).is_some() {
            return Err(Rejection::invalid(format!("duplicate param '{}'", p.name)));
        }
        if !def.params.iter().any(|d| d.name == p.name) {
            return Err(Rejection::invalid(format!("unknown param '{}'", p.name)));
        }
    }

    let mut values: HashMap<&str, Value> = HashMap::new();
    for d in &def.params {
        match given.get(d.name.as_str()) {
            None if d.kind == ParamKind::Bool => {
                values.insert(d.name.as_str(), Value::Flag(false));
            }
            None if d.required => return Err(Rejection::invalid(format!("missing required param '{}'", d.name))),
            None => {}
            Some(raw) => {
                values.insert(d.name.as_str(), validate(d, raw, &set.roots)?);
            }
        }
    }

    let mut args = Vec::with_capacity(def.args.len());
    for a in &def.args {
        match whole_placeholder(a) {
            None => args.push(a.clone()),
            Some(name) => match values.get(name) {
                Some(Value::Text(t)) => args.push(t.clone()),
                Some(Value::Path(_, s)) => args.push(s.clone()),
                Some(Value::Flag(on)) => {
                    if *on {
                        let flag = def.params.iter().find(|p| p.name == name).and_then(|p| p.flag.clone());
                        args.push(flag.unwrap_or_default());
                    }
                }
                None => {} // param tuỳ chọn không được cung cấp: bỏ phần tử
            },
        }
    }

    let cwd = match &def.cwd {
        Some(c) => match whole_placeholder(c).and_then(|n| values.get(n)) {
            Some(Value::Path(p, _)) => {
                if !p.is_dir() {
                    return Err(Rejection::invalid("cwd param is not a directory"));
                }
                p.clone()
            }
            _ => return Err(Rejection::invalid("cwd must reference a provided path param")),
        },
        None => set.roots.first().cloned().unwrap_or_else(|| PathBuf::from(".")),
    };

    Ok(Expanded { exe: def.exe.clone(), args, cwd })
}

fn validate(d: &ParamDef, raw: &str, roots: &[PathBuf]) -> Result<Value, Rejection> {
    match d.kind {
        ParamKind::Int => {
            let n: i64 = raw.parse().map_err(|_| Rejection::invalid(format!("param '{}' is not an integer", d.name)))?;
            if n.to_string() != raw {
                return Err(Rejection::invalid(format!("param '{}' is not in canonical decimal form", d.name)));
            }
            if d.min.is_some_and(|m| n < m) || d.max.is_some_and(|m| n > m) {
                return Err(Rejection::invalid(format!("param '{}' is out of range", d.name)));
            }
            Ok(Value::Text(n.to_string()))
        }
        ParamKind::Bool => match raw {
            "true" => Ok(Value::Flag(true)),
            "false" => Ok(Value::Flag(false)),
            _ => Err(Rejection::invalid(format!("param '{}' must be true or false", d.name))),
        },
        ParamKind::String => {
            let max = d.max_len.unwrap_or(256).min(256) as usize;
            if raw.chars().count() > max {
                return Err(Rejection::invalid(format!("param '{}' exceeds max_len", d.name)));
            }
            let pat = d.pattern.as_deref().unwrap_or("");
            let re = Regex::new(&format!("^(?:{pat})$"))
                .map_err(|e| Rejection::new(RejectReason::Internal, format!("bad pattern for '{}': {e}", d.name)))?;
            if !re.is_match(raw) {
                return Err(Rejection::invalid(format!("param '{}' does not match its pattern", d.name)));
            }
            Ok(Value::Text(raw.to_string()))
        }
        ParamKind::Path => {
            let canon = guard_path(raw, roots)?;
            let s = canon.display().to_string();
            Ok(Value::Path(canon, s))
        }
    }
}

const RESERVED: [&str; 22] = [
    "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2",
    "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
];

const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x400;

/// Path guard (plan §6.3): chặn prefix đặc biệt, tên thiết bị, ADS, reparse point; canonicalize rồi phải nằm trong root.
pub fn guard_path(raw: &str, roots: &[PathBuf]) -> Result<PathBuf, Rejection> {
    if raw.is_empty() || raw.contains('\0') {
        return Err(Rejection::invalid("empty or malformed path"));
    }
    if raw.starts_with("\\\\") || raw.starts_with("//") {
        return Err(Rejection::outside("device, verbatim and UNC paths are not allowed"));
    }
    let path = Path::new(raw);
    if !path.is_absolute() {
        return Err(Rejection::invalid("path must be absolute"));
    }
    // Chỉ cho phép ':' ở ổ đĩa (vị trí 1); mọi ':' khác là alternate data stream.
    if raw.char_indices().any(|(i, c)| c == ':' && i != 1) {
        return Err(Rejection::outside("alternate data streams are not allowed"));
    }
    for comp in raw.split(['\\', '/']) {
        let stem = comp.split('.').next().unwrap_or("").trim_end().to_ascii_uppercase();
        if RESERVED.contains(&stem.as_str()) {
            return Err(Rejection::outside(format!("reserved device name '{comp}'")));
        }
    }

    let meta = std::fs::symlink_metadata(path).map_err(|_| Rejection::invalid("path does not exist"))?;
    if meta.file_type().is_symlink() || is_reparse(&meta) {
        return Err(Rejection::outside("reparse points are not allowed"));
    }
    let canon = strip_verbatim(
        std::fs::canonicalize(path).map_err(|_| Rejection::invalid("path cannot be resolved"))?,
    );
    let c = canon.display().to_string().to_lowercase();
    for root in roots {
        let Ok(r) = std::fs::canonicalize(root) else { continue };
        let r = strip_verbatim(r).display().to_string().to_lowercase();
        let r = r.trim_end_matches('\\');
        if c == r || c.starts_with(&format!("{r}\\")) {
            return Ok(canon);
        }
    }
    Err(Rejection::outside("path is outside the allowed roots"))
}

#[cfg(windows)]
fn is_reparse(meta: &std::fs::Metadata) -> bool {
    use std::os::windows::fs::MetadataExt;
    meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
}

#[cfg(not(windows))]
fn is_reparse(_meta: &std::fs::Metadata) -> bool {
    false
}

/// `canonicalize` trên Windows trả `\\?\C:\...`; bỏ prefix để dùng và so sánh.
fn strip_verbatim(p: PathBuf) -> PathBuf {
    let s = p.display().to_string();
    match s.strip_prefix("\\\\?\\") {
        Some(rest) if !rest.starts_with("UNC\\") => PathBuf::from(rest),
        _ => p,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use worker_protocol::v1::RiskClass;

    fn temp_root(tag: &str) -> PathBuf {
        let p = std::env::temp_dir().join(format!("tbx-expand-{tag}-{}", uuid::Uuid::new_v4().simple()));
        std::fs::create_dir_all(&p).unwrap();
        p
    }

    fn param(name: &str, kind: ParamKind) -> ParamDef {
        ParamDef { name: name.into(), kind, required: false, min: None, max: None, flag: None, pattern: None, max_len: None }
    }

    fn set_with(root: &Path, args: &[&str], params: Vec<ParamDef>, cwd: Option<&str>) -> ActionSet {
        ActionSet {
            roots: vec![root.to_path_buf()],
            env_allow: vec![],
            actions: vec![ActionDef {
                id: "t.act".into(),
                version: 1,
                risk: RiskClass::Read,
                exe: PathBuf::from("C:\\Windows\\System32\\cmd.exe"),
                args: args.iter().map(|s| s.to_string()).collect(),
                cwd: cwd.map(String::from),
                max_timeout_seconds: 10,
                max_output_bytes: 1024,
                params,
            }],
        }
    }

    fn p(name: &str, value: &str) -> Param {
        Param { name: name.into(), value: value.into() }
    }

    fn run(set: &ActionSet, params: &[Param]) -> Result<Expanded, Rejection> {
        expand(set, &set.actions[0], params)
    }

    fn reason(r: Result<Expanded, Rejection>) -> RejectReason {
        r.expect_err("expected a rejection").reason
    }

    #[test]
    fn resolve_distinguishes_unknown_action_and_version() {
        let root = temp_root("res");
        let set = set_with(&root, &[], vec![], None);
        assert!(resolve(&set, "t.act", 1).is_ok());
        assert_eq!(resolve(&set, "nope", 1).unwrap_err().reason, RejectReason::UnknownAction);
        assert_eq!(resolve(&set, "t.act", 2).unwrap_err().reason, RejectReason::UnsupportedVersion);
    }

    #[test]
    fn int_is_range_checked_and_canonical() {
        let root = temp_root("int");
        let mut d = param("n", ParamKind::Int);
        d.required = true;
        d.min = Some(1);
        d.max = Some(10);
        let set = set_with(&root, &["x", "{n}"], vec![d], None);
        assert_eq!(run(&set, &[p("n", "7")]).unwrap().args, vec!["x", "7"]);
        for bad in ["0", "11", "+7", "007", "7 ", "1e1", "", "7; calc"] {
            assert_eq!(reason(run(&set, &[p("n", bad)])), RejectReason::InvalidParams, "value {bad:?}");
        }
    }

    #[test]
    fn missing_required_unknown_and_duplicate_params_are_invalid() {
        let root = temp_root("req");
        let mut d = param("n", ParamKind::Int);
        d.required = true;
        let set = set_with(&root, &["{n}"], vec![d], None);
        assert_eq!(reason(run(&set, &[])), RejectReason::InvalidParams);
        assert_eq!(reason(run(&set, &[p("n", "1"), p("zzz", "1")])), RejectReason::InvalidParams);
        assert_eq!(reason(run(&set, &[p("n", "1"), p("n", "2")])), RejectReason::InvalidParams);
    }

    #[test]
    fn bool_flag_is_emitted_only_when_true() {
        let root = temp_root("bool");
        let mut d = param("child", ParamKind::Bool);
        d.flag = Some("--child".into());
        let set = set_with(&root, &["a", "{child}"], vec![d], None);
        assert_eq!(run(&set, &[p("child", "true")]).unwrap().args, vec!["a", "--child"]);
        assert_eq!(run(&set, &[p("child", "false")]).unwrap().args, vec!["a"]);
        assert_eq!(run(&set, &[]).unwrap().args, vec!["a"]);
        assert_eq!(reason(run(&set, &[p("child", "yes")])), RejectReason::InvalidParams);
    }

    #[test]
    fn string_must_fully_match_pattern_and_length() {
        let root = temp_root("str");
        let mut d = param("name", ParamKind::String);
        d.required = true;
        d.pattern = Some("[a-z]+".into());
        d.max_len = Some(5);
        let set = set_with(&root, &["{name}"], vec![d], None);
        assert_eq!(run(&set, &[p("name", "abc")]).unwrap().args, vec!["abc"]);
        for bad in ["abc1", "ABC", "a b", "abcdef", "abc\n", "a&calc"] {
            assert_eq!(reason(run(&set, &[p("name", bad)])), RejectReason::InvalidParams, "value {bad:?}");
        }
    }

    #[test]
    fn value_with_metacharacters_stays_one_argv_element() {
        let root = temp_root("inj");
        let mut d = param("name", ParamKind::String);
        d.required = true;
        d.pattern = Some(".*".into());
        d.max_len = Some(64);
        let set = set_with(&root, &["/c", "echo", "{name}"], vec![d], None);
        let e = run(&set, &[p("name", "a & del /q * | b")]).unwrap();
        assert_eq!(e.args, vec!["/c", "echo", "a & del /q * | b"]);
    }

    #[test]
    fn path_inside_root_is_accepted_and_becomes_cwd() {
        let root = temp_root("in");
        let sub = root.join("proj");
        std::fs::create_dir_all(&sub).unwrap();
        let mut d = param("dir", ParamKind::Path);
        d.required = true;
        let set = set_with(&root, &["{dir}"], vec![d], Some("{dir}"));
        let e = run(&set, &[p("dir", &sub.display().to_string())]).unwrap();
        assert!(e.cwd.is_dir());
        assert!(e.args[0].to_lowercase().ends_with("proj"));
        // khác hoa/thường vẫn nằm trong root
        let upper = sub.display().to_string().to_uppercase();
        assert!(run(&set, &[p("dir", &upper)]).is_ok());
    }

    #[test]
    fn path_outside_root_and_special_forms_are_rejected() {
        let root = temp_root("out");
        let other = temp_root("other");
        let mut d = param("dir", ParamKind::Path);
        d.required = true;
        let set = set_with(&root, &["{dir}"], vec![d], None);
        let outside = other.display().to_string();
        assert_eq!(reason(run(&set, &[p("dir", &outside)])), RejectReason::PathOutsideRoot);
        let traversal = format!("{}\\..\\{}", root.display(), other.file_name().unwrap().to_string_lossy());
        assert_eq!(reason(run(&set, &[p("dir", &traversal)])), RejectReason::PathOutsideRoot);
        for bad in ["\\\\?\\C:\\Windows", "\\\\.\\PhysicalDrive0", "\\\\server\\share\\x", "//server/share"] {
            assert_eq!(reason(run(&set, &[p("dir", bad)])), RejectReason::PathOutsideRoot, "value {bad:?}");
        }
        let nul = format!("{}\\NUL", root.display());
        assert_eq!(reason(run(&set, &[p("dir", &nul)])), RejectReason::PathOutsideRoot);
        let ads = format!("{}:hidden", root.display());
        assert_eq!(reason(run(&set, &[p("dir", &ads)])), RejectReason::PathOutsideRoot);
        let missing = format!("{}\\nope", root.display());
        assert_eq!(reason(run(&set, &[p("dir", &missing)])), RejectReason::InvalidParams);
        assert_eq!(reason(run(&set, &[p("dir", "relative\\dir")])), RejectReason::InvalidParams);
    }

    #[cfg(windows)]
    #[test]
    fn junction_inside_root_is_rejected_as_reparse_point() {
        let root = temp_root("junc");
        let target = temp_root("junc-target");
        let link = root.join("link");
        let ok = std::process::Command::new("cmd")
            .args(["/c", "mklink", "/J"])
            .arg(&link)
            .arg(&target)
            .output()
            .map(|o| o.status.success())
            .unwrap_or(false);
        if !ok {
            eprintln!("skip: cannot create junction in this environment");
            return;
        }
        let mut d = param("dir", ParamKind::Path);
        d.required = true;
        let set = set_with(&root, &["{dir}"], vec![d], None);
        assert_eq!(reason(run(&set, &[p("dir", &link.display().to_string())])), RejectReason::PathOutsideRoot);
    }
}

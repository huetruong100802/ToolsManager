//! Nạp allowlist `actions.default.toml` và dựng CapabilitySnapshot (plan §6.3).
//!
//! P6 chỉ nạp, kiểm tra cấu trúc và quảng bá capability. Expand tham số, path guard và spawn thuộc P7.

use crate::error::WorkerError;
use serde::Deserialize;
use std::path::{Path, PathBuf};
use worker_protocol::v1::{ActionCapability, CapabilitySnapshot, Param, ParamSpec, RiskClass};

/// Bản mặc định nhúng sẵn trong binary; `--actions <toml>` ghi đè.
pub const DEFAULT_TOML: &str = include_str!("../../../config/actions.default.toml");

#[derive(Debug, Deserialize)]
struct RawConfig {
    #[serde(default)]
    roots: Vec<String>,
    #[serde(default)]
    env_allow: Vec<String>,
    #[serde(default)]
    action: Vec<RawAction>,
}

#[derive(Debug, Deserialize)]
struct RawAction {
    id: String,
    version: u32,
    risk: String,
    exe: String,
    #[serde(default)]
    args: Vec<String>,
    cwd: Option<String>,
    max_timeout_seconds: u32,
    max_output_bytes: u64,
    #[serde(default)]
    param: Vec<RawParam>,
}

#[derive(Debug, Deserialize)]
struct RawParam {
    name: String,
    kind: String,
    #[serde(default)]
    required: bool,
    min: Option<i64>,
    max: Option<i64>,
    flag: Option<String>,
    pattern: Option<String>,
    max_len: Option<u32>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ParamKind {
    Int,
    String,
    Bool,
    Path,
}

impl ParamKind {
    pub fn as_str(&self) -> &'static str {
        match self {
            ParamKind::Int => "int",
            ParamKind::String => "string",
            ParamKind::Bool => "bool",
            ParamKind::Path => "path",
        }
    }
}

#[derive(Debug, Clone)]
#[allow(dead_code)] // min/max/flag/pattern/max_len do expand của P7 dùng
pub struct ParamDef {
    pub name: String,
    pub kind: ParamKind,
    pub required: bool,
    pub min: Option<i64>,
    pub max: Option<i64>,
    pub flag: Option<String>,
    pub pattern: Option<String>,
    pub max_len: Option<u32>,
}

#[derive(Debug, Clone)]
#[allow(dead_code)] // exe/args/cwd/giới hạn do engine thực thi của P7 dùng
pub struct ActionDef {
    pub id: String,
    pub version: u32,
    pub risk: RiskClass,
    /// Đã thay `{exe_dir}`, `{data_dir}`, `{dotnet}` thành đường dẫn tuyệt đối.
    pub exe: PathBuf,
    pub args: Vec<String>,
    pub cwd: Option<String>,
    pub max_timeout_seconds: u32,
    pub max_output_bytes: u64,
    pub params: Vec<ParamDef>,
}

#[derive(Debug, Clone)]
#[allow(dead_code)] // env_allow do engine thực thi của P7 dùng
pub struct ActionSet {
    pub roots: Vec<PathBuf>,
    pub env_allow: Vec<String>,
    pub actions: Vec<ActionDef>,
}

/// Giá trị cho placeholder cấp file.
pub struct LoadContext {
    pub data_dir: PathBuf,
    pub exe_dir: PathBuf,
    pub dotnet: Option<PathBuf>,
}

impl LoadContext {
    pub fn detect(data_dir: &Path) -> LoadContext {
        let exe_dir = std::env::current_exe()
            .ok()
            .and_then(|p| p.parent().map(Path::to_path_buf))
            .unwrap_or_default();
        LoadContext { data_dir: absolute(data_dir), exe_dir, dotnet: find_in_path("dotnet") }
    }
}

fn absolute(p: &Path) -> PathBuf {
    std::path::absolute(p).unwrap_or_else(|_| p.to_path_buf())
}

/// Tìm `<name>.exe` (hoặc `<name>`) trong PATH, trả đường dẫn tuyệt đối.
pub fn find_in_path(name: &str) -> Option<PathBuf> {
    let path = std::env::var_os("PATH")?;
    for dir in std::env::split_paths(&path) {
        for candidate in [format!("{name}.exe"), name.to_string()] {
            let p = dir.join(&candidate);
            if p.is_file() {
                return Some(absolute(&p));
            }
        }
    }
    None
}

impl ActionSet {
    pub fn load(path: Option<&Path>, ctx: &LoadContext) -> Result<ActionSet, WorkerError> {
        match path {
            Some(p) => {
                let text = std::fs::read_to_string(p)
                    .map_err(|e| WorkerError::config(format!("cannot read actions file {}: {e}", p.display())))?;
                Self::parse(&text, ctx)
            }
            None => Self::parse(DEFAULT_TOML, ctx),
        }
    }

    pub fn parse(text: &str, ctx: &LoadContext) -> Result<ActionSet, WorkerError> {
        let raw: RawConfig =
            toml::from_str(text).map_err(|e| WorkerError::config(format!("invalid actions toml: {e}")))?;

        let mut roots = Vec::new();
        for r in &raw.roots {
            let expanded = expand_file_placeholders(r, ctx, "root")?;
            roots.push(PathBuf::from(expanded.ok_or_else(|| WorkerError::config(format!("root '{r}' uses {{dotnet}}")))?));
        }

        let mut actions: Vec<ActionDef> = Vec::new();
        for a in raw.action {
            if actions.iter().any(|x| x.id == a.id && x.version == a.version) {
                return Err(WorkerError::config(format!("duplicate action {} v{}", a.id, a.version)));
            }
            let def = build_action(a, ctx)?;
            if let Some(def) = def {
                actions.push(def);
            }
        }
        Ok(ActionSet { roots, env_allow: raw.env_allow, actions })
    }

    /// Tạo các root nếu thiếu (plan §6.3).
    pub fn ensure_roots(&self) -> Result<(), WorkerError> {
        for r in &self.roots {
            std::fs::create_dir_all(r)
                .map_err(|e| WorkerError::config(format!("cannot create root {}: {e}", r.display())))?;
        }
        Ok(())
    }

    pub fn snapshot(&self, ctx: &LoadContext) -> CapabilitySnapshot {
        let actions = self
            .actions
            .iter()
            .map(|a| ActionCapability {
                action_id: a.id.clone(),
                version: a.version,
                risk: a.risk as i32,
                params: a
                    .params
                    .iter()
                    .map(|p| ParamSpec { name: p.name.clone(), kind: p.kind.as_str().to_string(), required: p.required })
                    .collect(),
            })
            .collect();
        let mut facts = vec![Param { name: "exe_dir".into(), value: ctx.exe_dir.display().to_string() }];
        if let Some(d) = &ctx.dotnet {
            facts.push(Param { name: "dotnet_path".into(), value: d.display().to_string() });
        }
        CapabilitySnapshot { actions, facts }
    }
}

/// Thay placeholder cấp file. `None` nếu cần `{dotnet}` mà chưa resolve được.
fn expand_file_placeholders(s: &str, ctx: &LoadContext, what: &str) -> Result<Option<String>, WorkerError> {
    let mut out = s.replace("{data_dir}", &ctx.data_dir.display().to_string());
    out = out.replace("{exe_dir}", &ctx.exe_dir.display().to_string());
    if out.contains("{dotnet}") {
        match &ctx.dotnet {
            Some(d) => out = out.replace("{dotnet}", &d.display().to_string()),
            None => return Ok(None),
        }
    }
    if out.contains('{') || out.contains('}') {
        return Err(WorkerError::config(format!("{what} '{s}' has unknown placeholder")));
    }
    Ok(Some(out))
}

/// `Some(name)` nếu `s` đúng nguyên dạng `{name}`.
pub(crate) fn whole_placeholder(s: &str) -> Option<&str> {
    let inner = s.strip_prefix('{')?.strip_suffix('}')?;
    (!inner.is_empty() && inner.chars().all(|c| c.is_ascii_alphanumeric() || c == '_')).then_some(inner)
}

/// Mỗi phần tử hoặc là literal hoặc đúng nguyên `{name}` (không nội suy chuỗi).
fn check_arg(s: &str, params: &[ParamDef], action: &str) -> Result<(), WorkerError> {
    if !s.contains('{') && !s.contains('}') {
        return Ok(());
    }
    match whole_placeholder(s) {
        Some(name) if params.iter().any(|p| p.name == name) => Ok(()),
        Some(name) => Err(WorkerError::config(format!("action {action}: placeholder {{{name}}} has no matching param"))),
        None => Err(WorkerError::config(format!("action {action}: '{s}' interpolates inside an argument"))),
    }
}

fn parse_risk(s: &str, action: &str) -> Result<RiskClass, WorkerError> {
    Ok(match s {
        "read" => RiskClass::Read,
        "build_test" => RiskClass::BuildTest,
        "process_control" => RiskClass::ProcessControl,
        "modify" => RiskClass::Modify,
        "device_control" => RiskClass::DeviceControl,
        "admin" => RiskClass::Admin,
        other => return Err(WorkerError::config(format!("action {action}: unknown risk '{other}'"))),
    })
}

fn build_action(a: RawAction, ctx: &LoadContext) -> Result<Option<ActionDef>, WorkerError> {
    let id = a.id.clone();
    let risk = parse_risk(&a.risk, &id)?;

    let mut params = Vec::new();
    for p in a.param {
        let kind = match p.kind.as_str() {
            "int" => ParamKind::Int,
            "string" => ParamKind::String,
            "bool" => ParamKind::Bool,
            "path" => ParamKind::Path,
            other => return Err(WorkerError::config(format!("action {id}: param {} has unknown kind '{other}'", p.name))),
        };
        if kind == ParamKind::Bool && p.flag.is_none() {
            return Err(WorkerError::config(format!("action {id}: bool param {} needs 'flag'", p.name)));
        }
        if kind == ParamKind::String {
            if p.pattern.is_none() {
                return Err(WorkerError::config(format!("action {id}: string param {} needs 'pattern'", p.name)));
            }
            match p.max_len {
                Some(n) if n <= 256 => {}
                _ => return Err(WorkerError::config(format!("action {id}: string param {} needs max_len <= 256", p.name))),
            }
        }
        if params.iter().any(|x: &ParamDef| x.name == p.name) {
            return Err(WorkerError::config(format!("action {id}: duplicate param {}", p.name)));
        }
        params.push(ParamDef {
            name: p.name,
            kind,
            required: p.required,
            min: p.min,
            max: p.max,
            flag: p.flag,
            pattern: p.pattern,
            max_len: p.max_len,
        });
    }

    for arg in &a.args {
        check_arg(arg, &params, &id)?;
    }
    if let Some(cwd) = &a.cwd {
        check_arg(cwd, &params, &id)?;
    }

    let exe = match expand_file_placeholders(&a.exe, ctx, "exe")? {
        Some(e) => PathBuf::from(e),
        None => {
            tracing::warn!(action = %id, "dropping action: {{dotnet}} not found in PATH");
            return Ok(None);
        }
    };
    if !exe.is_file() {
        tracing::warn!(action = %id, exe = %exe.display(), "dropping action: executable not found");
        return Ok(None);
    }

    Ok(Some(ActionDef {
        id,
        version: a.version,
        risk,
        exe,
        args: a.args,
        cwd: a.cwd,
        max_timeout_seconds: a.max_timeout_seconds,
        max_output_bytes: a.max_output_bytes,
        params,
    }))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Dùng chính file exe của test làm "exe tồn tại" để không phụ thuộc toolbox-probe đã build chưa.
    fn ctx_with_dotnet(dotnet: bool) -> LoadContext {
        let me = std::env::current_exe().unwrap();
        LoadContext {
            data_dir: PathBuf::from("C:\\data"),
            exe_dir: me.parent().unwrap().to_path_buf(),
            dotnet: dotnet.then(|| me.clone()),
        }
    }

    fn one_action(extra: &str, exe: &str) -> String {
        let me = std::env::current_exe().unwrap().display().to_string().replace('\\', "\\\\");
        let exe = if exe.is_empty() { me } else { exe.to_string() };
        format!(
            "[[action]]\nid=\"t\"\nversion=1\nrisk=\"read\"\nexe=\"{exe}\"\nmax_timeout_seconds=5\nmax_output_bytes=10\n{extra}"
        )
    }

    #[test]
    fn default_toml_parses_and_lists_probe_actions() {
        let ctx = LoadContext { data_dir: PathBuf::from("C:\\data"), exe_dir: PathBuf::new(), dotnet: None };
        // exe_dir rỗng: các action probe bị bỏ (exe không tồn tại) nhưng file vẫn hợp lệ.
        let set = ActionSet::parse(DEFAULT_TOML, &ctx).unwrap();
        assert_eq!(set.roots, vec![PathBuf::from("C:\\data\\work")]);
        assert!(set.env_allow.contains(&"SYSTEMROOT".to_string()));
        assert!(set.actions.iter().all(|a| a.id != "dotnet.version"));
    }

    #[test]
    fn default_toml_declares_all_seven_actions() {
        let raw: RawConfig = toml::from_str(DEFAULT_TOML).unwrap();
        let ids: Vec<&str> = raw.action.iter().map(|a| a.id.as_str()).collect();
        for want in [
            "probe.identity",
            "system.hostname",
            "dotnet.version",
            "probe.exit",
            "probe.spam",
            "probe.sleep",
            "probe.mark",
        ] {
            assert!(ids.contains(&want), "missing {want}");
        }
    }

    #[test]
    fn snapshot_reports_actions_params_and_facts() {
        let set = ActionSet::parse(&one_action("args=[\"{n}\"]\n[[action.param]]\nname=\"n\"\nkind=\"int\"\nrequired=true\n", ""), &ctx_with_dotnet(true)).unwrap();
        let snap = set.snapshot(&ctx_with_dotnet(true));
        assert_eq!(snap.actions.len(), 1);
        assert_eq!(snap.actions[0].action_id, "t");
        assert_eq!(snap.actions[0].risk, RiskClass::Read as i32);
        assert_eq!(snap.actions[0].params[0].kind, "int");
        assert!(snap.actions[0].params[0].required);
        let names: Vec<&str> = snap.facts.iter().map(|f| f.name.as_str()).collect();
        assert_eq!(names, vec!["exe_dir", "dotnet_path"]);
    }

    #[test]
    fn missing_dotnet_drops_only_that_action() {
        let text = one_action("", "{dotnet}");
        let set = ActionSet::parse(&text, &ctx_with_dotnet(false)).unwrap();
        assert!(set.actions.is_empty());
        let set = ActionSet::parse(&text, &ctx_with_dotnet(true)).unwrap();
        assert_eq!(set.actions.len(), 1);
    }

    #[test]
    fn interpolation_inside_arg_is_rejected() {
        let text = one_action("args=[\"--x={n}\"]\n[[action.param]]\nname=\"n\"\nkind=\"int\"\n", "");
        assert_eq!(ActionSet::parse(&text, &ctx_with_dotnet(true)).unwrap_err().code, crate::error::EXIT_CONFIG);
    }

    #[test]
    fn placeholder_without_param_and_bad_kind_are_rejected() {
        let t1 = one_action("args=[\"{n}\"]\n", "");
        assert!(ActionSet::parse(&t1, &ctx_with_dotnet(true)).is_err());
        let t2 = one_action("[[action.param]]\nname=\"n\"\nkind=\"float\"\n", "");
        assert!(ActionSet::parse(&t2, &ctx_with_dotnet(true)).is_err());
        let t3 = one_action("[[action.param]]\nname=\"n\"\nkind=\"string\"\n", "");
        assert!(ActionSet::parse(&t3, &ctx_with_dotnet(true)).is_err());
    }

    #[test]
    fn unknown_risk_and_duplicates_are_rejected() {
        let t = one_action("", "").replace("risk=\"read\"", "risk=\"nuclear\"");
        assert!(ActionSet::parse(&t, &ctx_with_dotnet(true)).is_err());
        let twice = format!("{}\n{}", one_action("", ""), one_action("", ""));
        assert!(ActionSet::parse(&twice, &ctx_with_dotnet(true)).is_err());
    }
}

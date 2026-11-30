using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using Toolbox.Core;
using Toolbox.Core.Agents;
using Toolbox.Core.Workspaces;

namespace Toolbox.Mcp
{
    /// <summary>
    /// MCP server tối giản qua stdio (JSON-RPC, mỗi message một dòng), cho agent tra cứu, chạy, đăng ký và sửa tool trong danh sách.
    /// Chỉ hỗ trợ capability "tools": list_tools, run_tool, register_tool, update_tool, unregister_tool.
    /// </summary>
    public sealed partial class McpServer
    {
        private const string DefaultProtocolVersion = "2025-06-18";
        private const int DefaultTimeoutSeconds = 60;
        private const int MaxTimeoutSeconds = 600;

        private readonly Func<ToolStore> _loadStore;
        private readonly string _workspaceId;
        private readonly Func<WorkspaceStore> _loadWorkspaces;
        private readonly string _runsDir;
        private SessionRuns _session;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        /// <param name="loadStore">Đọc lại tools.json mỗi lần gọi để thấy ngay thay đổi từ GUI.</param>
        /// <param name="workspaceId">Null: toàn máy, quản lý mọi tool. Có giá trị: chỉ quản lý tool gắn với workspace này.</param>
        /// <param name="loadWorkspaces">Đọc lại workspaces.json mỗi lần gọi. Bắt buộc khi có workspaceId.</param>
        /// <param name="runsDir">Thư mục log của tác vụ do agent khởi chạy. Null: thư mục mặc định của Toolbox.</param>
        /// <param name="agent">Danh tính agent (--agent). Có giá trị: kiểm quyền, ghi nhật ký, và trong workspace thì sửa tool dùng chung chỉ là đề xuất. Null: như trước.</param>
        public McpServer(Func<ToolStore> loadStore, string workspaceId = null, Func<WorkspaceStore> loadWorkspaces = null, string runsDir = null, AgentContext agent = null)
        {
            _agent = agent;
            _loadStore = loadStore;
            _workspaceId = workspaceId;
            _loadWorkspaces = loadWorkspaces;
            _runsDir = runsDir;
        }

        private bool Scoped => _workspaceId != null;

        /// <summary>Workspace của phiên này, đọc lại mỗi lần gọi để thấy thay đổi từ GUI. Trả về null kèm lỗi nếu chưa đăng ký.</summary>
        private Workspace CurrentWorkspace(out string error)
        {
            error = null;
            if (!Scoped)
                return null;
            try
            {
                var workspace = _loadWorkspaces?.Invoke().Find(_workspaceId);
                if (workspace == null)
                    error = $"Workspace \"{_workspaceId}\" chưa được đăng ký trong Toolbox. Mở Toolbox, thêm workspace rồi kết nối lại agent từ cửa sổ Kết nối agent.";
                return workspace;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                error = "Không đọc được danh sách workspace: " + ex.Message;
                return null;
            }
        }

        public void Run(TextReader input, TextWriter output)
        {
            try
            {
                Loop(input, output);
            }
            finally
            {
                // Agent ngắt kết nối thì dừng các tác vụ nó đã khởi chạy, không để lại tiến trình mồ côi.
                Close();
            }
        }

        /// <summary>Dừng các tác vụ do phiên này khởi chạy. Gọi khi kết thúc phiên (Run tự gọi).</summary>
        public void Close()
        {
            var session = _session;
            _session = null;
            session?.Dispose();
        }

        private void Loop(TextReader input, TextWriter output)
        {
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var response = Handle(line);
                if (response == null)
                    continue;
                output.Write(response);
                output.Write('\n');
                output.Flush();
            }
        }

        /// <summary>Xử lý một message; trả về null với notification.</summary>
        internal string Handle(string line)
        {
            Dictionary<string, object> request;
            try
            {
                request = _json.Deserialize<Dictionary<string, object>>(line);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return Error(null, -32700, "Parse error");
            }
            if (request == null)
                return Error(null, -32600, "Invalid request");

            var isNotification = !request.TryGetValue("id", out var id);
            var method = request.TryGetValue("method", out var m) ? m as string : null;
            var parameters = request.TryGetValue("params", out var p) ? p as Dictionary<string, object> : null;

            object result;
            try
            {
                switch (method)
                {
                    case "initialize":
                        result = Initialize(parameters);
                        break;
                    case "ping":
                        result = new Dictionary<string, object>();
                        break;
                    case "tools/list":
                        result = new Dictionary<string, object> { ["tools"] = ToolDefinitions() };
                        break;
                    case "tools/call":
                        result = CallTool(parameters);
                        break;
                    default:
                        return isNotification ? null : Error(id, -32601, "Method not found: " + method);
                }
            }
            catch (InvalidParamsException ex)
            {
                return isNotification ? null : Error(id, -32602, ex.Message);
            }

            return isNotification
                ? null
                : _json.Serialize(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
        }

        private object Initialize(Dictionary<string, object> parameters)
        {
            // Chỉ dùng phần "tools" ổn định giữa các phiên bản giao thức nên nhận version client đề nghị.
            var version = parameters != null && parameters.TryGetValue("protocolVersion", out var v) && v is string s ? s : DefaultProtocolVersion;
            NoteClient(parameters);
            return new Dictionary<string, object>
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new Dictionary<string, object> { ["tools"] = new Dictionary<string, object>() },
                ["serverInfo"] = new Dictionary<string, object>
                {
                    ["name"] = "toolbox",
                    ["version"] = Assembly.GetExecutingAssembly().GetName().Version.ToString(3),
                },
                ["instructions"] = Instructions(),
            };
        }

        private string Instructions()
        {
            if (!Scoped)
                return "Toolbox chứa danh sách tool người dùng đã đăng ký trên máy. "
                    + "Dùng list_tools để tìm tool trước khi tự viết script mới; dùng run_tool để chạy. "
                    + "overview path=<thư mục repo> cho bản đồ lệnh của repo đó (chỉ xem; muốn chạy thì kết nối agent với workspace của repo).";
            var workspace = CurrentWorkspace(out var error);
            if (error != null)
                return error;
            if (HasAgentContext)
                return GenericInstructions(workspace);
            return $"Toolbox đang giới hạn trong workspace \"{workspace.Name}\": chỉ thấy, chạy và sửa tool đã gắn với workspace này. "
                + "register_tool đăng ký tool rồi gắn vào workspace này; unregister_tool chỉ gỡ khỏi workspace, không xoá khỏi thư viện. "
                + "Để chạy app, server hay e2e của workspace: list_setup để xem profile, bộ chạy và lệnh, rồi run_profile hoặc run_stack thay vì tự đoán lệnh. "
                + "Tác vụ do agent khởi chạy dừng khi phiên kết thúc.";
        }

        private object[] ToolDefinitions() => Scoped && HasAgentContext
            ? GenericToolDefinitions()
            : CoreToolDefinitions().Concat(Scoped ? SetupToolDefinitions().Concat(ManageToolDefinitions()).ToArray() : new object[] { MachineOverviewDefinition() }).ToArray();

        /// <summary>overview cho phiên toàn máy: chỉ xem bản đồ lệnh của một thư mục, bắt buộc path.</summary>
        private static object MachineOverviewDefinition() =>
            Tool("overview", OverviewDoc + " Phiên toàn máy chỉ xem, không chạy: thư mục chưa đăng ký cho id detected:..., "
                    + "thư mục đã là workspace thì cho bản đồ của workspace đó; muốn chạy thì kết nối agent với workspace.",
                OverviewProps("Đường dẫn tuyệt đối tới thư mục repo cần xem."), "path");

        private static object[] CoreToolDefinitions() => new object[]
        {
            new Dictionary<string, object>
            {
                ["name"] = "list_tools",
                ["description"] = "Liệt kê hoặc tìm tool đã đăng ký trong Toolbox: id, tên, mô tả, tag, đường dẫn, tham số mặc định, file còn tồn tại không. "
                    + "Nên gọi trước khi viết script/tool mới để dùng lại tool có sẵn.",
                ["inputSchema"] = Schema(new Dictionary<string, object>
                {
                    ["query"] = Property("string", "Từ khoá tìm trong id/tên/mô tả/tag (không phân biệt dấu). Bỏ trống để lấy tất cả."),
                    ["tag"] = Property("string", "Chỉ lấy tool có tag này."),
                    ["limit"] = Property("integer", $"Số tool tối đa một lần. Mặc định {DefaultListLimit}, tối đa {MaxListLimit}. Nhiều hơn thì kết quả có total và nextOffset."),
                    ["offset"] = Property("integer", "Bỏ qua bao nhiêu tool đầu, để đọc trang tiếp (lấy từ nextOffset)."),
                }),
            },
            new Dictionary<string, object>
            {
                ["name"] = "run_tool",
                ["description"] = "Chạy một tool đã đăng ký theo id. "
                    + "wait=false (mặc định): mở tool như người dùng bấm, trả về PID — dùng cho app có giao diện hoặc server giả lập. "
                    + "wait=true: chạy ẩn, chờ xong rồi trả exitCode + stdout/stderr — chỉ cho tool console (.exe/.com/.bat/.cmd/.ps1/.py) và lệnh.",
                ["inputSchema"] = Schema(new Dictionary<string, object>
                {
                    ["id"] = Property("string", "Id của tool (lấy từ list_tools)."),
                    ["args"] = Property("string", "Tham số dòng lệnh. Bỏ trống thì dùng tham số mặc định đã đăng ký."),
                    ["wait"] = Property("boolean", "true: chờ tool chạy xong và lấy output."),
                    ["timeoutSeconds"] = Property("integer", $"Chỉ khi wait=true. Mặc định {DefaultTimeoutSeconds}, tối đa {MaxTimeoutSeconds}."),
                }, "id"),
            },
            new Dictionary<string, object>
            {
                ["name"] = "register_tool",
                ["description"] = "Đăng ký một tool trên máy để dùng lại sau. Trùng path hoặc cùng nội dung file với tool đã có thì cập nhật tool đó. "
                    + "File/thư mục nhỏ (≤50MB) được chép vào thư viện Toolbox để không mất khi file gốc bị di chuyển; lớn hơn thì giữ đường dẫn gốc. "
                    + "App đã cài trong Program Files không được chép: truyền setupPath là file bộ cài (.exe/.msi) để Toolbox chép bộ cài, người khác có thể cài từ đó. "
                    + "Chạy một lệnh (vd: python -m ai_autopilot) thay vì file: truyền command, khi đó path là thư mục làm việc và không chép file. "
                    + "Đọc warnings trong kết quả.",
                ["inputSchema"] = Schema(new Dictionary<string, object>
                {
                    ["name"] = Property("string", "Tên hiển thị."),
                    ["path"] = Property("string", "Đường dẫn tuyệt đối tới file chạy hoặc thư mục. Cho phép %ENV%. Với command thì là thư mục làm việc."),
                    ["id"] = Property("string", "Tuỳ chọn. Id kebab-case; bỏ trống thì sinh từ name. Trùng id của tool khác thì báo lỗi."),
                    ["args"] = Property("string", "Tham số dòng lệnh mặc định."),
                    ["command"] = Property("string", "Lệnh chạy tại thư mục path, vd: python -m ai_autopilot. Tool thành lệnh: không chép, không đóng gói, không dùng setupPath."),
                    ["description"] = Property("string", "Mô tả ngắn để tìm kiếm và để agent khác hiểu."),
                    ["tags"] = ArrayProperty("Tag để lọc, vd: [\"modbus\", \"plc\"]."),
                    ["notes"] = Property("string", "Ghi chú: cách dùng, lưu ý, lý do đăng ký."),
                    ["setupPath"] = Property("string", "Đường dẫn tuyệt đối tới bộ cài .exe/.msi của app, nếu app cần cài trên máy khác."),
                }, "name", "path"),
            },
            new Dictionary<string, object>
            {
                ["name"] = "update_tool",
                ["description"] = "Sửa thông tin của một tool đã đăng ký. Chỉ các trường được truyền mới đổi. "
                    + "Đổi path không chép lại file và đưa tool về store=link; muốn chép lại thì unregister_tool rồi register_tool.",
                ["inputSchema"] = Schema(new Dictionary<string, object>
                {
                    ["id"] = Property("string", "Id của tool (lấy từ list_tools)."),
                    ["name"] = Property("string", "Tên hiển thị mới."),
                    ["path"] = Property("string", "Đường dẫn tuyệt đối mới. Cho phép %ENV%."),
                    ["args"] = Property("string", "Tham số dòng lệnh mặc định mới."),
                    ["reason"] = Property("string", "Lý do sửa. Trong workspace, update_tool chỉ gửi đề xuất cho người dùng duyệt; lý do giúp họ quyết định."),
                    ["command"] = Property("string", "Lệnh mới chạy tại thư mục path (đổi tool thành lệnh). Xem register_tool."),
                    ["description"] = Property("string", "Mô tả mới."),
                    ["tags"] = ArrayProperty("Danh sách tag mới (thay toàn bộ)."),
                    ["notes"] = Property("string", "Ghi chú mới."),
                }, "id"),
            },
            new Dictionary<string, object>
            {
                ["name"] = "unregister_tool",
                ["description"] = "Bỏ một tool khỏi danh sách. Không xoá file gốc và không xoá bản chép trong thư viện, nên có thể khôi phục từ sao lưu.",
                ["inputSchema"] = Schema(new Dictionary<string, object>
                {
                    ["id"] = Property("string", "Id của tool (lấy từ list_tools)."),
                }, "id"),
            },
        };

        private object CallTool(Dictionary<string, object> parameters)
        {
            var name = parameters != null && parameters.TryGetValue("name", out var n) ? n as string : null;
            var arguments = parameters != null && parameters.TryGetValue("arguments", out var a) && a is Dictionary<string, object> d
                ? d
                : new Dictionary<string, object>();

            try
            {
                // Phiên có workspace mà workspace chưa đăng ký thì mọi lệnh đều báo lỗi, không làm gì.
                var workspace = CurrentWorkspace(out var scopeError);
                if (scopeError != null)
                    return ToolResult(scopeError, isError: true);

                var agentError = AgentError(name, arguments, out var agentRecord);
                if (agentError != null)
                    return ToolResult(agentError, isError: true);
                TouchAgent();
                _proposed = false;
                var outcome = Dispatch(name, arguments, workspace, agentRecord);
                RecordActivity(name, arguments, outcome, agentRecord, _proposed && !IsError(outcome) ? "pending" : null);
                return outcome;
            }
            // Lỗi đầu vào hoặc lỗi file là kết quả tool (isError), không phải lỗi JSON-RPC để agent thử lại theo cách khác.
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is ArgumentException || ex is KeyNotFoundException)
            {
                return ToolResult(ex.Message, isError: true);
            }
        }

        private object Dispatch(string name, Dictionary<string, object> arguments, Workspace workspace, AgentRecord record)
        {
            if (GenericNames.Contains(name))
                return GenericCall(name, arguments, workspace, record);
                switch (name)
                {
                    case "list_tools":
                        return ListTools(_loadStore(), arguments, workspace);
                    case "run_tool":
                        return RunTool(_loadStore(), arguments, workspace);
                    case "list_setup":
                    case "run_profile":
                    case "run_custom":
                    case "run_stack":
                    case "run_action":
                    case "run_status":
                    case "run_stop":
                    case "prepare_worktree":
                    case "add_tool":
                    case "remove_tool":
                    case "bind_library_tool":
                    case "create_profile":
                    case "update_profile":
                    case "delete_profile":
                    case "create_custom":
                    case "update_custom":
                    case "delete_custom":
                    case "create_stack":
                    case "update_stack":
                    case "delete_stack":
                    case "set_worktree":
                        return SetupCall(name, arguments, workspace);
                    case "register_tool":
                    case "update_tool":
                    case "unregister_tool":
                        return WriteTool(name, arguments, workspace, record);
                    default:
                        throw new InvalidParamsException("Unknown tool: " + name);
                }
        }

        /// <summary>
        /// register_tool, update_tool, unregister_tool. Đọc-sửa-ghi trong một khoá để không ghi đè thay đổi của GUI.
        /// Lỗi đầu vào ném trước khi Save, nên danh sách trên đĩa không đổi.
        /// </summary>
        private object WriteTool(string name, Dictionary<string, object> arguments, Workspace workspace, AgentRecord record = null)
        {
            using (ToolStore.Lock())
            {
                var store = _loadStore();
                store.Actor = "mcp";

                switch (name)
                {
                    case "register_tool":
                        return RegisterTool(store, arguments, workspace);
                    case "update_tool":
                    {
                        if (workspace != null && HasAgentContext)
                            return ProposeToolUpdate(store, arguments, workspace, record);
                        var id = GetString(arguments, "id");
                        if (workspace != null && !IsBound(workspace, id))
                            return NotInWorkspace(id);
                        var updated = AgentTools.Update(store, id, ToRequest(arguments));
                        store.Save();
                        return ToolResult(Describe(updated), isError: false);
                    }
                    default:
                        return Unregister(store, GetString(arguments, "id"), workspace);
                }
            }
        }

        /// <summary>Trong workspace: chỉ tạo mới hoặc sửa tool đã gắn; trùng tool ngoài workspace thì từ chối và không lưu gì.</summary>
        private object RegisterTool(ToolStore store, Dictionary<string, object> arguments, Workspace workspace)
        {
            var outcome = AgentTools.Register(store, ToRequest(arguments));
            if (workspace != null && HasAgentContext && !outcome.Created)
            {
                // Trùng tool đã có: chỉ gắn vào workspace, không lưu (store chưa Save) nên tool dùng chung giữ nguyên.
                var existing = _loadStore().Find(outcome.Tool.Id) ?? outcome.Tool;
                if (!IsBound(workspace, existing.Id))
                    BindInWorkspace(existing);
                return ToolResult($"Đã có tool \"{existing.Id}\" trong thư viện nên đã gắn vào workspace, không sửa tool dùng chung. "
                    + "Muốn đổi thông tin tool thì dùng update_tool để gửi đề xuất cho người dùng duyệt.", isError: false);
            }
            if (workspace != null && !outcome.Created && !IsBound(workspace, outcome.Tool.Id))
                return ToolResult($"Đã có tool \"{outcome.Tool.Id}\" trong thư viện nhưng không thuộc workspace này nên agent không sửa được. "
                    + "Đổi name hoặc path để đăng ký tool khác, hoặc nhờ người dùng gắn tool đó vào workspace trong Toolbox.", isError: true);

            store.Save();
            if (workspace != null)
                BindInWorkspace(outcome.Tool);
            return ToolResult(Describe(outcome), isError: false);
        }

        /// <summary>Trong workspace: chỉ gỡ khỏi workspace, giữ tool trong thư viện. Toàn máy: bỏ khỏi thư viện và khỏi mọi workspace.</summary>
        private object Unregister(ToolStore store, string id, Workspace workspace)
        {
            if (string.IsNullOrWhiteSpace(id))
                return ToolResult("Thiếu id. Dùng list_tools để xem id.", isError: true);

            if (workspace != null)
            {
                if (!IsBound(workspace, id))
                    return NotInWorkspace(id);
                var workspaces = _loadWorkspaces();
                workspaces.Find(_workspaceId)?.UnbindLibrary(id);
                workspaces.Save();
                return ToolResult($"Đã gỡ \"{id}\" khỏi workspace. Tool vẫn còn trong thư viện.", isError: false);
            }

            if (!store.Remove(id))
                return ToolResult($"Không có tool \"{id}\". Dùng list_tools để xem id.", isError: true);
            store.Save();
            if (_loadWorkspaces != null)
            {
                var workspaces = _loadWorkspaces();
                if (workspaces.UnbindToolEverywhere(id) > 0)
                    workspaces.Save();
            }
            return ToolResult($"Đã bỏ \"{id}\" khỏi danh sách. File gốc và bản chép trong thư viện vẫn còn.", isError: false);
        }

        private void BindInWorkspace(ToolEntry tool)
        {
            var workspaces = _loadWorkspaces();
            var workspace = workspaces.Find(_workspaceId);
            if (workspace != null && workspace.BindLibrary(tool))
                workspaces.Save();
        }

        private bool IsBound(Workspace workspace, string toolId) =>
            !string.IsNullOrEmpty(toolId) && workspace.Binding(toolId) != null;

        private static object NotInWorkspace(string id) =>
            ToolResult($"Tool \"{id}\" không thuộc workspace này nên không thao tác được. Dùng list_tools để xem tool của workspace.", isError: true);

        private static AgentTools.Request ToRequest(Dictionary<string, object> arguments) => new AgentTools.Request
        {
            Name = GetString(arguments, "name"),
            Path = GetString(arguments, "path"),
            Id = GetString(arguments, "id"),
            Args = GetString(arguments, "args"),
            Command = GetString(arguments, "command"),
            Description = GetString(arguments, "description"),
            Tags = GetStrings(arguments, "tags"),
            Notes = GetString(arguments, "notes"),
            SetupPath = GetString(arguments, "setupPath"),
        };

        private string Describe(AgentTools.Outcome outcome)
        {
            var tool = outcome.Tool;
            var view = new Dictionary<string, object>
            {
                ["created"] = outcome.Created,
                ["id"] = tool.Id,
                ["name"] = tool.Name,
                ["path"] = tool.ResolvedPath,
                ["store"] = tool.Store.ToString().ToLowerInvariant(),
                ["pack"] = tool.Pack.ToString().ToLowerInvariant(),
                ["exists"] = tool.PathExists,
                ["warnings"] = outcome.Warnings.ToArray(),
            };
            if (tool.Fingerprint != null)
                view["fingerprint"] = tool.Fingerprint;
            if (tool.IsCommand)
                view["command"] = tool.Command;
            return _json.Serialize(view);
        }

        /// <summary>Số tool tối đa list_tools trả về một lần khi agent không nêu limit: đủ cho thư viện thường gặp, không nuốt hết ngữ cảnh của agent khi thư viện lớn.</summary>
        internal const int DefaultListLimit = 100;
        internal const int MaxListLimit = 500;

        private object ListTools(ToolStore store, Dictionary<string, object> arguments, Workspace workspace)
        {
            var tag = GetString(arguments, "tag");
            var limit = Math.Max(1, Math.Min(MaxListLimit, IntArg(arguments, "limit", DefaultListLimit)));
            var offset = Math.Max(0, IntArg(arguments, "offset", 0));
            var matches = store.Search(GetString(arguments, "query"), tag == null ? null : new[] { tag })
                .Where(t => workspace == null || workspace.Binding(t.Id) != null)
                .ToList();
            // Chỉ kiểm file của trang được trả về, không đọc đĩa cho cả thư viện.
            var tools = matches.Skip(offset).Take(limit)
                .Select(t => new Dictionary<string, object>
                {
                    ["id"] = t.Id,
                    ["name"] = t.Name,
                    ["description"] = t.Description ?? "",
                    ["tags"] = t.Tags,
                    ["path"] = t.ResolvedPath,
                    ["args"] = t.Args ?? "",
                    ["command"] = t.Command ?? "",
                    ["exists"] = t.PathExists,
                })
                .ToList();

            if (matches.Count == 0 && workspace != null)
                return ToolResult($"Workspace \"{workspace.Name}\" chưa có tool nào khớp.", isError: false);
            if (matches.Count == 0)
                return ToolResult($"Không có tool nào khớp (tổng {store.Tools.Count} tool đã đăng ký).", isError: false);
            // Vừa một trang thì trả mảng như trước; nhiều hơn thì kèm tổng số và chỗ đọc tiếp để agent biết còn thiếu.
            if (offset == 0 && matches.Count <= limit)
                return ToolResult(_json.Serialize(tools), isError: false);
            var page = new Dictionary<string, object> { ["total"] = matches.Count, ["offset"] = offset, ["tools"] = tools };
            if (offset + tools.Count < matches.Count)
            {
                page["nextOffset"] = offset + tools.Count;
                page["hint"] = "Còn tool chưa liệt kê. Thu hẹp bằng query hoặc tag, hoặc gọi lại với offset = nextOffset.";
            }
            return ToolResult(_json.Serialize(page), isError: false);
        }

        private object RunTool(ToolStore store, Dictionary<string, object> arguments, Workspace workspace)
        {
            var id = GetString(arguments, "id");
            if (string.IsNullOrWhiteSpace(id))
                return ToolResult("Thiếu id. Dùng list_tools để xem id.", isError: true);

            var tool = store.Find(id);
            if (tool == null)
                return ToolResult($"Không có tool \"{id}\". Dùng list_tools để xem id.", isError: true);

            var binding = workspace?.Binding(id);
            if (workspace != null && binding == null)
                return NotInWorkspace(id);

            // Không truyền args thì dùng tham số riêng của workspace (nếu có), còn lại để Runner dùng tham số trong thư viện.
            var args = GetString(arguments, "args");
            if (string.IsNullOrWhiteSpace(args) && !string.IsNullOrWhiteSpace(binding?.Args))
                args = binding.Args;
            var wait = arguments.TryGetValue("wait", out var w) && w is bool b && b;
            var timeout = DefaultTimeoutSeconds;
            if (arguments.TryGetValue("timeoutSeconds", out var t) && t != null)
            {
                try { timeout = Math.Max(1, Math.Min(MaxTimeoutSeconds, Convert.ToInt32(t))); }
                catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException) { }
            }

            try
            {
                if (!wait)
                {
                    var pid = Runner.Start(tool, args);
                    RecordUse(tool.Id);
                    return ToolResult($"Đã mở \"{tool.Name}\"" + (pid.HasValue ? $" (PID {pid})." : "."), isError: false);
                }

                var result = Runner.RunAndCapture(tool, args, TimeSpan.FromSeconds(timeout));
                RecordUse(tool.Id);
                var header = result.TimedOut
                    ? $"Quá {timeout}s, đã dừng tiến trình."
                    : $"exitCode: {result.ExitCode}";
                var text = $"{header}\n\n[stdout]\n{result.Output}\n\n[stderr]\n{result.Error}";
                return ToolResult(text, isError: result.TimedOut || result.ExitCode != 0);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is NotSupportedException
                                       || ex is InvalidOperationException || ex is Win32Exception)
            {
                return ToolResult(ex.Message, isError: true);
            }
        }

        private static Dictionary<string, object> ToolResult(string text, bool isError) => new Dictionary<string, object>
        {
            ["content"] = new object[] { new Dictionary<string, object> { ["type"] = "text", ["text"] = text } },
            ["isError"] = isError,
        };

        private static Dictionary<string, object> Schema(Dictionary<string, object> properties, params string[] required)
        {
            var schema = new Dictionary<string, object> { ["type"] = "object", ["properties"] = properties };
            if (required.Length > 0)
                schema["required"] = required;
            return schema;
        }

        private static Dictionary<string, object> Property(string type, string description) =>
            new Dictionary<string, object> { ["type"] = type, ["description"] = description };

        private static Dictionary<string, object> ArrayProperty(string description) => new Dictionary<string, object>
        {
            ["type"] = "array",
            ["items"] = new Dictionary<string, object> { ["type"] = "string" },
            ["description"] = description,
        };

        private static string GetString(Dictionary<string, object> arguments, string key) =>
            arguments.TryGetValue(key, out var value) ? value as string : null;

        private static List<string> GetStrings(Dictionary<string, object> arguments, string key) =>
            arguments.TryGetValue(key, out var value) && value is IEnumerable items && !(value is string)
                ? items.Cast<object>().OfType<string>().ToList()
                : null;

        /// <summary>Ghi nhận lần chạy qua MCP. Best-effort: lỗi ghi file không làm mất việc đã chạy.</summary>
        private void RecordUse(string id)
        {
            try
            {
                using (ToolStore.Lock())
                {
                    var store = _loadStore();
                    store.MarkUsed(id);
                    store.Save();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
            }
        }

        private string Error(object id, int code, string message) =>
            _json.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new Dictionary<string, object> { ["code"] = code, ["message"] = message },
            });

        private sealed class InvalidParamsException : Exception
        {
            public InvalidParamsException(string message) : base(message) { }
        }
    }
}

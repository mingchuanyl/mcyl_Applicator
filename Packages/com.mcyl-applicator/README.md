# com.mcyl-applicator

mcyl 的 VRChat 头像工具集。依赖 **NDMF**（`nadena.dev.ndmf`）与 VRChat Avatars SDK 3。

## NDMF 组件（构建期生效）

| 组件 | 挂载位置 | 作用 |
|---|---|---|
| `Scale Applicator` | 任意对象 | 按 XYZ 独立倍数缩放目标对象；Inspector 内有「预览 / 取消预览」按钮，NDMF 构建时自动处理预览基准，不会叠加两次缩放。 |
| `Shadow Toggle Config` | **Avatar 根节点** | 自动生成 `UseShadowToggle` 的 Int 参数与 FX 层，为所有含 `_UseShadow` 属性的材质生成开/关动画。 |

两者都实现了 `INDMFEditorOnly`，**不会被打包进上传的头像**。

### 关于「源资产不被修改」

阴影开关插件在构建期会把 FX Controller 与 `VRCExpressionParameters` **克隆**后再改，
生成的 clip 用 `ctx.AssetSaver` 注册。因此：

* 工程里你自己的 `.controller` / 表达式参数资产在上传结束后保持原样；
* 反复上传不会在源 controller 里堆积 `ShadowToggle_*` 层。

## 编辑器工具窗口

* `Tools/材质/智能材质属性同步工具`：把源材质属性批量同步到多个目标材质。用户预设保存在 `Assets/mcyl-applicator/LilToonPresets`，包内自带预设只读。
* `tools/游戏对象名称搜索替换`：批量搜索替换子物体名称。
* `tools/形态键传输工具`：BlendShape 权重在对象间传输。
* `MANKALO/Avatar_Matcher`：把「Animator_Avatar」的骨骼姿势套到「Bugged_Avatar」上。
* `Tools/.../AnimationAutoGenerator`：按参数批量生成 Bool/Int 切换层（写入目标 controller）。

## 程序集

| 程序集 | 平台 | 内容 |
|---|---|---|
| `com.mcyl-applicator` | 全平台 | `Runtime/`：`ScaleApplicator`、`ShadowToggleConfig`（INDMFEditorOnly 组件） |
| `com.mcyl-applicator.Editor` | **Editor only** | `Editor/`：NDMF 插件、Inspector、工具窗口 |

> `Editor/` 目录里的 asmdef 必须保持 `"includePlatforms": ["Editor"]`。
> Unity 的「Editor 文件夹 = 仅编辑器」规则在放入 asmdef 后失效，漏掉这个字段会让编辑器代码被打进构建。

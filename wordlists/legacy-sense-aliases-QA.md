# 旧学习义项迁移别名审查

旧七份 CSV 共 268 条包内记录、257 个独立义项。本次逐条比较旧中文、词性及语境与新 ECDICT 显示释义/完整释义，采用人工确认白名单。

| 结果 | 数量 |
|---|---:|
| 确认映射的旧义项 | 121 |
| 对应的新稳定义项 | 121 |
| 保留原身份及历史的旧义项 | 136 |
| 无同词形/同词性的正式候选 | 107 |
| 有候选但义项不同或证据不足 | 29 |

## 身份与合并规则

`legacyId = SHA256(Normalize(en) + U+001F + Normalize(zh) + U+001F + Normalize(pos))`，结果为 64 位小写十六进制。Normalize 与原代码一致：Unicode NFKC、去首尾空白、连续空白合为一个空格、小写化。

canonicalId 必须是正式包中已经存在的 ecdict 稳定 ID。每条记录给出旧 sourceId 及人工确认的具体语义理由；相同英文和词性只是查找候选条件，不是通过理由。未确认项不写入别名表，仍保留原身份、语境及历史。

同义改写、明确包含的常用含义可迁移；材料/力学/有限元专义不能仅因中文碰巧相同就合并。尤其不能把“应力”并入“精神压力”、把“应变”并入“张力”、把材料“疲劳”并入身心“疲劳”。

`acknowledge-admit`（承认）保留映射，`acknowledge-credit`（论文致谢）继续独立。新词性组同时展示多个词义，不足以证明旧的两个独立学习义项已经分别掌握，因此不能据此合并历史掌握记录。121 个确认映射分别对应 121 个不同的新稳定 ID。

未映射的旧考试样例历史继续保存；不等于自动进入新考试包。原科研样例仍可独立学习。历史记录保留与当前词库出题资格应分别处理。

## 有候选但未迁移的 29 项

| 旧 sourceId | 旧义项 | 保留原因 |
|---|---|---|
| acknowledge-credit | 致谢 | 旧论文致谢与承认是两个独立学习义项；新词性组展示多义不能成为合并掌握历史的依据，保留科研写作义独立性。 |
| approach-method | 处理问题的方法 | 旧名词为处理方法，新名词仅接近/入门，未包含方法义；不得与动词靠近混并。 |
| assembly-matrix | 组装 | 旧义为按自由度累加单元矩阵，新义为集会/机械装配，数学操作保持独立。 |
| bias-systematic | 系统性偏差 | 旧义为测量系统偏差，新名词为偏见/斜纹，统计与测量专义保持独立。 |
| ceramic-inorganic | 陶瓷材料 | 旧义为材料类别，新名词只列陶瓷制品；保留材料专义，避免物品与材料层次混同。 |
| coherent-logical | 连贯的 | 旧义为逻辑连贯，新主释义混合耦合/清晰；保留旧清晰语境，暂不迁移。 |
| column-structural | 柱 | 短释义为专栏/圆柱/纵队，未明确表达承重构件；保留结构专义。 |
| commute-work | 通勤 | 旧义为上下班通勤，新主释义为交换/折偿/减轻；完整附属往来义不足以替换主考察义。 |
| compatible-fit | 兼容的 | 旧义为设备兼容，新主释义一般共处/适合，仅专业补充含兼容；暂保留设备义。 |
| connection-joint | 连接节点 | 旧义为可传力的连接节点，新义只表达一般连接关系；不把构件专义归为泛义。 |
| creep-time | 蠕变 | 旧义为持续荷载下时间相关变形，新义为爬行/蠕动，物理概念不同。 |
| deflection-displacement | 挠度 | 旧义为梁挠度，新义为偏向/歪斜，未明确位移度量专义。 |
| emission-release | 排放 | 旧义为空气污染物排放，新主释义发射/射出/发行未明确该语境。 |
| empirical-observed | 基于实证的 | 旧义强调观测/实验实证，新短释义主要为经验主义；本轮不确认术语等价。 |
| fatigue-cyclic | 疲劳 | 旧义为循环应力引起的材料损伤，新义为身心疲劳；中文同字也不合并。 |
| hinge-pin | 铰接节点 | 旧义为理想力学铰接节点，新义为普通铰链/关键，约束传力专义保持独立。 |
| incentive-motivate | 激励因素 | 旧义为外部激励条件，新名词仅动机；不把外部因素与动机无条件并作一个学习项。 |
| initiative-plan | 倡议 | 旧义为具体倡议/计划，新义主要为主动行动/首创精神/主动权，暂不自动合并。 |
| mesh-grid | 网格 | 旧义为求解域的数值网格，新义为网孔/网丝/网眼，不迁移有限元专义。 |
| reaction-support | 支座反力 | 旧义为支座约束反力，新义为泛反应/反作用，未明确结构边界反力。 |
| redundancy-loadpath | 结构冗余 | 旧义为失效后仍有传力路线的结构冗余，新义为过多/冗长，不合并。 |
| residual-balance | 残差 | 旧义为代入方程的残差，新义为残渣/剩余/余数，不迁移数学专义。 |
| stiffness-resistance | 刚度 | 旧义为抗变形刚度，新义为坚硬/呆板，不能以相近中文替代物理量。 |
| strain-deformation | 应变 | 旧义为相对变形应变，新义为紧张/拉紧/张力；量纲与物理含义不同。 |
| stress-mechanics | 应力 | 旧义为应力，新主学习义为压力/紧迫；即使完整原文含应力也保留专业学习独立性。 |
| substantial-considerable | 相当大的 | 旧义为数量相当大，新源释义为实质/物质/有内容，缺少数量义。 |
| subtle-slight | 细微的 | 旧义为差别细微，新主释义为敏锐/精细/狡猾；暂不替换当前考察义。 |
| survey-questionnaire | 问卷调查 | 旧义为问卷调查，新主释义为纵览/视察/测量；保留问卷方法语境。 |
| viable-survive | 能持续运作的 | 旧义为项目可持续运作，新义为可养活/生长发育，语境和主考察义不同。 |

## 无正式候选的 107 项

这些项没有匹配的正式词形和词性，因此无需推测同义关系。多数是科研专业词组；继续使用原词条和原学习记录。

adaptivity-mesh, adhesion-bond, amenity-facility, anisotropy-direction, annealing-heat, aquifer-groundwater, arable-farmable, artifact-measurement, axial-force, baseline-reference, benchmark-reference, bending-moment, biodiversity-variety, boundary-condition, brittleness-fracture, buckling-instability, bulk-modulus, calibrate-instrument, cantilever-member, carpool-share, confidence-interval, confounder-factor, constitutive-law, contact-pair, convergence-solution, dataset-collection, dead-load, deforestation-clear, degree-of-freedom, demographic-population, desalination-salt, diaphragm-horizontal, dirichlet-condition, discretization-finite, dislocation-defect, doubly-reinforced, ductility-deform, effective-length, elastic-modulus, element-matrix, element-quality, endangered-risk, error-estimator, extrapolate-beyond, finite-element, flexural-rigidity, fossil-fuel, fracture-toughness, galerkin-method, gauss-quadrature, global-stiffness-matrix, grain-boundary, hardness-indentation, heat-treatment, hourglass-mode, integration-point, isoparametric-element, jacobian-matrix, landfill-site, live-load, livelihood-income, load-path, mass-matrix, mesh-refinement, methodology-framework, microstructure-organization, moment-frame, neumann-condition, neutral-axis, node-discrete, numerical-locking, outlier-extreme, overcrowded-crowded, oxidation-reaction, peer-review, plasticity-irreversible, poisson-ratio, porosity-void, precipitation-weather, prestress-impose, quenching-cool, renewable-replenish, replication-independent, resilient-recover, robustness-stability, section-modulus, serviceability-usage, shape-function, shear-force, slenderness-ratio, statistical-significance, sustainable-continue, tempering-reheat, tensile-strength, thermal-expansion, time-step, torsion-twist, truss-framework, uncertainty-doubt, urbanization-growth, vaccination-immunize, validate-test, viscoelasticity-time, watershed-drainage, weak-form, work-hardening, yield-strength.

## 质量核验

- 257 个旧义项均被分类为确认映射或保留；不存在未审查而默认合并的条目。
- 全部 legacyId 从旧 CSV 实际中文、词形、词性重新计算，未使用 sourceId 字符串作为哈希。
- 121 个 legacyId 均唯一，并分别对应 121 个不同的新稳定 ID；所有目标 ID 存在于当前正式词包；不存在同一旧哈希指向多个新 ID。
- stress-mental 已确认映射，stress-mechanics、strain-deformation、fatigue-cyclic、assembly-matrix、mesh-grid、residual-balance 均未写入映射。
- 此文件不会改写原 CSV、正式词包、词库构建脚本或代码。

## 审查源快照

| 原 CSV | SHA-256 |
|---|---|
| cet4.csv | 30edf769ecb2458754448ec6704b18549b8a54fb03e0a8cef66bd9848beb4d4d |
| cet6.csv | 7f6ecd9d4db15fe3bd6375bdd698e10c1efe90d1197053b8d1beb8330b304dc4 |
| ielts.csv | 4ffac17ea1c409539f9304eaa73cbe897a7723dbb461453bf4b1185df5b8eee2 |
| academic.csv | 35250988224722b6c85344d18cf7e830614996c9f9fa52a007dc44f47cb0bbdc |
| structures.csv | 8e8ac5c1f256a1432e567d7fc55e07c7b27cc3660d1ced3c00b821b21d6ff1bf |
| materials.csv | 662f8a22d3f2a923c81e0176632be1a02c1bd84da88de6cd2fb2aefbb709c400 |
| fem.csv | 0c4366fe67e089bda0945f5e1d5e29024ef88a128ae66190b1ea5c671a77373d |

正式词库：ECDICT 39cfb9672c0906b63569e0453c2e6abfb9ab182a，包版本 1.0.0。后续如果主学习义实质变化，应重新检查相关映射；不能仅靠稳定 ID 保留旧的语义判断。

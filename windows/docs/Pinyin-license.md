# 中文拼音依赖与许可

2027-01-02 核验。Windows 版保留 `TinyPinyin.Net 1.0.2`，用于记忆词条的离线同音匹配。该版本的上游仓库采用 MIT 许可，版权标注为 Copyright (c) 2017 Jay.M.Hu。随包提供 [MIT 许可原文](../licenses/TinyPinyin.Net-MIT.txt)。

## 版本对应关系

1. [NuGet 1.0.2](https://www.nuget.org/packages/TinyPinyin.Net/1.0.2) 的包内清单未写入许可字段，项目和仓库地址都指向 `hueifeng/TinyPinyin.Net`。
2. 该仓库的 [1.0.2 发布提交](https://github.com/hueifeng/TinyPinyin.Net/commit/600ace4e1deee845fdcae5145d6fe2dedfc4087c) 同时包含 [MIT 许可](https://github.com/hueifeng/TinyPinyin.Net/blob/600ace4e1deee845fdcae5145d6fe2dedfc4087c/LICENSE) 和 [项目文件](https://github.com/hueifeng/TinyPinyin.Net/blob/600ace4e1deee845fdcae5145d6fe2dedfc4087c/TinyPinyin/TinyPinyin.csproj)。项目声明的包名、版本、程序集版本 `1.0.0.2` 及目标框架 `netstandard2.0`、`net461`、`net5.0` 与本机还原的包一致。随附的 MIT 许可与该提交的许可文件逐字节相同。
3. 核验时，NuGet 本地包元数据的内容哈希与 `VoiceDive.Core/packages.lock.json` 一致。Windows 发布目录中的 `TinyPinyin.dll` 与包内 `lib/net5.0/TinyPinyin.dll` 的 SHA-256 均为 `e96c07f690338c5913e461b9b1d45700889cc9c7ad9082b0f253279f3b9f08b1`。

## 算法来源与随附材料

.NET 项目的说明将核心算法归功于 [promeG/TinyPinyin](https://github.com/promeG/TinyPinyin/tree/b65acaaff3553da583c71ee15dac8f7ded443219)。该项目采用 [Apache-2.0](https://github.com/promeG/TinyPinyin/blob/b65acaaff3553da583c71ee15dac8f7ded443219/LICENSE)。发布时一并保留 [Apache-2.0 许可原文](../licenses/TinyPinyin-Apache-2.0.txt) 和本说明。Windows 版没有另外加载 Java 运行库。

以上核验针对当前锁定版本。更换依赖或升级版本时需重新核对来源、许可和二进制文件。

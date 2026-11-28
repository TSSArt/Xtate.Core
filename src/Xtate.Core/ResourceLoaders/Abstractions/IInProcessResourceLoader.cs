// Copyright © 2019-2026 Sergii Artemenko
// 
// This file is part of the Xtate project. <https://xtate.net/>
// 
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published
// by the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// 
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace Xtate.ResourceLoaders;

/// <summary>
///     A resource loader whose documents belong to the process: resources embedded in an assembly, a store the host keeps
///     for its state machines. A state machine needs no permission to load through it. Any other
///     <see cref="IResourceLoader" /> is taken to reach outside the process and needs
///     <see cref="Xtate.Security.SecurityPermissions.LoadExternalResources" />.
/// </summary>
public interface IInProcessResourceLoader : IResourceLoader;

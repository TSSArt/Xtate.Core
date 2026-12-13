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

using System.IO;
using Xtate.IoBoundTask;
using Xtate.Logging;

namespace Xtate.Persistence.Services;

/// <summary>
///     Persists to the file system: a folder per partition (<c>host</c>, <c>sm-&lt;session id&gt;</c>) and a file per
///     key in it; storages without a partition are files directly in the directory. Partition and key are escaped
///     (<see cref="Uri.EscapeDataString(string)" />) so any session id gives a valid file name.
/// </summary>
[InstantiatedByIoC]
public class FileStorageProvider : IStorageProvider
{
	private const int StorageUnreadableEventId = 15201;

	private const int StorageRemovedEventId = 15202;

	public required IFileStorageOptions Options { private get; [SetByIoC] init; }

	public required Func<Stream, ValueTask<ITransactionalStorage>> TransactionalStorageFactory { private get; [SetByIoC] init; }

	private string RootDirectory => Path.Combine(AppContext.BaseDirectory, Options.Directory);

	public required IIoBoundTask IoBoundTask { private get; [SetByIoC] init; }

	public required ILogger<FileStorageProvider> Logger { private get; [SetByIoC] init; }

#region Interface IStorageProvider

	public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string key)
	{
		var directory = GetDirectory(partition);

		var stream = await IoBoundTask.Factory.StartNew(OpenOrCreate, (directory, Escape(key))).ConfigureAwait(false);

		try
		{
			return await TransactionalStorageFactory(stream).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// A damaged file, or a torn last write: nobody else knows which file it is. A file that is locked fails before this.
			if (ex is PersistenceException && Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(Level.Error,
								   eventId: StorageUnreadableEventId,
								   $@"Storage cannot be read. Partition: [{partition:@partition}], Key: [{key:@key}], Path: [{stream.Name:@path}], Length: [{stream.Length:@length}].",
								   ex).ConfigureAwait(false);
			}

			await stream.DisposeAsync().ConfigureAwait(false);

			throw;
		}

		static FileStream OpenOrCreate(object? state)
		{
			var (directory, file) = ((string, string))state!;

			var path = Path.Combine(directory, file);

			Directory.CreateDirectory(directory);

			return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 4096, useAsync: true);
		}
	}

	public ValueTask RemoveTransactionalStorage(string? partition, string key)
	{
		var path = Path.Combine(GetDirectory(partition), Escape(key));

		return new ValueTask(IoBoundTask.Factory.StartNew(Action, path));

		static void Action(object? state)
		{
			var path = (string)state!;

			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
	}

	public async ValueTask RemoveAllTransactionalStorage(string? partition)
	{
		var directory = GetDirectory(partition);

		Func<object?, int> delete = partition is null ? DeleteFiles : DeleteDirectory;

		var count = await IoBoundTask.Factory.StartNew(delete, directory).ConfigureAwait(false);

		// A machine that ends removes its partition: that is routine. Only the removal of all files is told at Info.
		var level = partition is null && count > 0 ? Level.Info : Level.Debug;

		if (Logger.IsEnabled(level))
		{
			await Logger.Write(level, eventId: StorageRemovedEventId, $@"Persisted data is removed. Partition: [{partition:@partition}], Files: [{count:@files}].").ConfigureAwait(false);
		}

		return;

		static int DeleteDirectory(object? state)
		{
			var directory = (string)state!;

			if (!Directory.Exists(directory))
			{
				return 0;
			}

			var count = Directory.GetFiles(directory).Length;

			Directory.Delete(directory, recursive: true);

			return count;
		}

		static int DeleteFiles(object? state)
		{
			var directory = (string)state!;

			var count = 0;

			if (Directory.Exists(directory))
			{
				foreach (var file in Directory.GetFiles(directory))
				{
					File.Delete(file);

					count++;
				}
			}

			return count;
		}
	}

#endregion

	private string GetDirectory(string? partition) => partition is null ? RootDirectory : Path.Combine(RootDirectory, Escape(partition));

	private static string Escape(string name) => Uri.EscapeDataString(name);
}

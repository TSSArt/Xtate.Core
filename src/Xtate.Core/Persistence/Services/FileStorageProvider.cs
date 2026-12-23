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
using System.Text;
using Xtate.IoBoundTask;
using Xtate.Logging;

namespace Xtate.Persistence.Services;

/// <summary>
///     Persists to the file system: a folder per partition (<c>host</c>, <c>sm-&lt;session id&gt;</c>) and a file per
///     key in it; storages without a partition are files directly in the directory. Partition and key are escaped
///     (<see cref="Escape" />) so any session id gives a valid file name of its own inside the directory.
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
				await Logger.Write(
								Level.Error,
								StorageUnreadableEventId,
								$@"Storage cannot be read. Partition: [{partition:@partition}], Key: [{key:@key}], Path: [{stream.Name:@path}], Length: [{stream.Length:@length}].",
								ex)
							.ConfigureAwait(false);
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
			await Logger.Write(level, StorageRemovedEventId, $@"Persisted data is removed. Partition: [{partition:@partition}], Files: [{count:@files}].").ConfigureAwait(false);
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

	/// <summary>
	///     The file name of a partition or a key. Lowercase ASCII letters, digits, <c>-</c> and <c>_</c> stay; every other
	///     byte of the UTF-8 name, a capital letter and a dot too, is <c>%XX</c>. Two names never give file names that
	///     differ by case only, and no file name is <c>.</c>, <c>..</c>, ends with a dot or is a device of Windows. The
	///     empty name is refused: it would be the directory itself.
	/// </summary>
	/// <exception cref="ArgumentException">The name is empty.</exception>
	private static string Escape(string name)
	{
		Infra.RequiresNonEmptyString(name);

		var bytes = Encoding.UTF8.GetBytes(name);
		var escaped = new StringBuilder(bytes.Length);

		foreach (var b in bytes)
		{
			if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'_')
			{
				escaped.Append((char)b);
			}
			else
			{
				escaped.Append('%').Append(b.ToString(@"X2"));
			}
		}

		var fileName = escaped.ToString();

		return IsDeviceName(fileName) ? @"%" + ((byte)fileName[0]).ToString(@"X2") + fileName.Substring(1) : fileName;
	}

	/// <summary>The name opens a device on Windows (<c>con</c>, <c>prn</c>, <c>aux</c>, <c>nul</c>, <c>com1</c>–<c>com9</c>, <c>lpt1</c>–<c>lpt9</c>), not a file.</summary>
	private static bool IsDeviceName(string name) =>
		name is @"con" or @"prn" or @"aux" or @"nul"
			or ['c', 'o', 'm', >= '1' and <= '9']
			or ['l', 'p', 't', >= '1' and <= '9'];
}

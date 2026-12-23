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
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>What <see cref="StreamStorage" /> holds: its pooled memory is given back, and a stream it cannot hold is refused.</summary>
[TestClass]
public class StreamStorageResourcesDefectTest
{
	[TestMethod]
	public async Task Dispose_DisposesTheInMemoryStorageOfAnEmptyStream()
	{
		var created = new List<TrackedInMemoryStorage>();
		var storage = CreateStorage(new MemoryStream(), created);
		await storage.InitializeAsync();
		new Bucket(storage).Add(key: "k", value: "v");
		await storage.CheckPoint(0);

		// ReSharper disable once MethodHasAsyncOverload
		storage.Dispose();

		Assert.HasCount(expected: 1, created);
		Assert.IsTrue(created[0].Disposed, message: "The in-memory storage gives its pooled memory back when the storage is disposed.");
	}

	[TestMethod]
	public async Task DisposeAsync_DisposesTheInMemoryStorageOfAnEmptyStream()
	{
		var created = new List<TrackedInMemoryStorage>();
		var storage = CreateStorage(new MemoryStream(), created);
		await storage.InitializeAsync();
		new Bucket(storage).Add(key: "k", value: "v");
		await storage.CheckPoint(0);

		await storage.DisposeAsync();

		Assert.HasCount(expected: 1, created);
		Assert.IsTrue(created[0].Disposed, message: "The in-memory storage gives its pooled memory back when the storage is disposed.");
	}

	[TestMethod]
	public async Task DisposeAsync_DisposesTheInMemoryStorageReadFromTheStream()
	{
		var stream = new MemoryStream();

		await using (var first = CreateStorage(stream, []))
		{
			await first.InitializeAsync();
			new Bucket(first).Add(key: "k", value: "v");
			await first.CheckPoint(0);
		}

		var created = new List<TrackedInMemoryStorage>();
		var storage = CreateStorage(stream, created);
		await storage.InitializeAsync();

		await storage.DisposeAsync();

		Assert.HasCount(expected: 1, created);
		Assert.IsTrue(created[0].Disposed, message: "The in-memory storage gives its pooled memory back when the storage is disposed.");
	}

	[TestMethod]
	public async Task Shrink_GivesBackTheMemoryOfOverwrittenValues()
	{
		var created = new List<TrackedInMemoryStorage>();
		await using var storage = CreateStorage(new MemoryStream(), created);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);

		bucket.Add(key: "k", value: "v0");
		await storage.CheckPoint(0);
		bucket.Add(key: "k", value: "v1");
		await storage.CheckPoint(0);
		await storage.Shrink();

		Assert.IsTrue(created[0].Disposed, message: "The memory that holds the overwritten value is given back by the shrink.");
		Assert.AreEqual(expected: "v1", bucket.TryGet(key: "k", out string? value) ? value : null);
	}

	[TestMethod]
	public async Task Shrink_KeepsChangesThatAreNotCommitted()
	{
		var created = new List<TrackedInMemoryStorage>();
		var stream = new MemoryStream();

		await using (var storage = CreateStorage(stream, created))
		{
			await storage.InitializeAsync();
			var bucket = new Bucket(storage);

			bucket.Add(key: "k", value: "v0");
			await storage.CheckPoint(0);
			bucket.Add(key: "k", value: "v1");
			await storage.CheckPoint(0);
			bucket.Add(key: "k", value: "v2");
			await storage.Shrink();

			Assert.AreEqual(expected: "v2", bucket.TryGet(key: "k", out string? value) ? value : null);
			await storage.CheckPoint(0);
		}

		await using var reopened = CreateStorage(stream, []);
		await reopened.InitializeAsync();

		Assert.AreEqual(expected: "v2", new Bucket(reopened).TryGet(key: "k", out string? reread) ? reread : null);
	}

	[TestMethod]
	public async Task StreamOfFourGigabytes_IsRefused()
	{
		await using var storage = CreateStorage(new ReportedLengthStream(0x1_0000_0000L), []);

		await AssertPersistenceException(storage);
	}

	[TestMethod]
	public async Task StreamOfThreeGigabytes_IsRefusedAsPersistenceException()
	{
		await using var storage = CreateStorage(new ReportedLengthStream(0xC000_0000L), []);

		await AssertPersistenceException(storage);
	}

	private static async Task AssertPersistenceException(StreamStorage storage)
	{
		try
		{
			await storage.InitializeAsync();
		}
		catch (PersistenceException)
		{
			return;
		}
		catch (Exception ex)
		{
			Assert.Fail($"A stream that is too long is reported as {ex.GetType().Name}, not as PersistenceException.");
		}

		Assert.Fail("A stream that is too long is opened as a storage.");
	}

	private static StreamStorage CreateStorage(Stream stream, List<TrackedInMemoryStorage> created) =>
		new(stream, disposeStream: false)
		{
			InMemoryStorageFactory = writeOnly => Track(new TrackedInMemoryStorage(writeOnly), created),
			InMemoryStorageBaselineFactory = memory => Track(new TrackedInMemoryStorage(memory.Span), created),
			Logger = Mock.Of<ILogger<StreamStorage>>()
		};

	private static TrackedInMemoryStorage Track(TrackedInMemoryStorage storage, List<TrackedInMemoryStorage> created)
	{
		created.Add(storage);

		return storage;
	}

	private sealed class TrackedInMemoryStorage : InMemoryStorage
	{
		public TrackedInMemoryStorage(bool writeOnly) : base(writeOnly) { }

		public TrackedInMemoryStorage(ReadOnlySpan<byte> baseline) : base(baseline) { }

		public bool Disposed { get; private set; }

		protected override void Dispose(bool disposing)
		{
			Disposed = true;

			base.Dispose(disposing);
		}
	}

	/// <summary>A stream that says it is longer than it is: nobody allocates gigabytes in a test.</summary>
	private sealed class ReportedLengthStream(long length) : MemoryStream
	{
		public override long Length => length;
	}
}

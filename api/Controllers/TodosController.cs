using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using TodoApi.Data;
using TodoApi.Models;

namespace TodoApi.Controllers;

[ApiController]
[Route("api/todos")]
public class TodosController(TodoDbContext db, IDistributedCache cache) : ControllerBase
{
    private const string ListCacheKey = "todos:all";

    public record CreateTodoRequest(string Title);
    public record UpdateTodoRequest(string Title, bool IsDone);

    [HttpGet]
    public async Task<ActionResult<List<TodoItem>>> GetAll()
    {
        var cached = await cache.GetStringAsync(ListCacheKey);
        if (cached is not null)
        {
            return Ok(JsonSerializer.Deserialize<List<TodoItem>>(cached));
        }

        var todos = await db.TodoItems.OrderBy(t => t.Id).ToListAsync();
        await cache.SetStringAsync(
            ListCacheKey,
            JsonSerializer.Serialize(todos),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) });

        return Ok(todos);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TodoItem>> GetById(int id)
    {
        var todo = await db.TodoItems.FindAsync(id);
        return todo is null ? NotFound() : Ok(todo);
    }

    [HttpPost]
    public async Task<ActionResult<TodoItem>> Create(CreateTodoRequest request)
    {
        var todo = new TodoItem { Title = request.Title };
        db.TodoItems.Add(todo);
        await db.SaveChangesAsync();
        await cache.RemoveAsync(ListCacheKey);

        return CreatedAtAction(nameof(GetById), new { id = todo.Id }, todo);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, UpdateTodoRequest request)
    {
        var todo = await db.TodoItems.FindAsync(id);
        if (todo is null) return NotFound();

        todo.Title = request.Title;
        todo.IsDone = request.IsDone;
        await db.SaveChangesAsync();
        await cache.RemoveAsync(ListCacheKey);

        return NoContent();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var todo = await db.TodoItems.FindAsync(id);
        if (todo is null) return NotFound();

        db.TodoItems.Remove(todo);
        await db.SaveChangesAsync();
        await cache.RemoveAsync(ListCacheKey);

        return NoContent();
    }
}

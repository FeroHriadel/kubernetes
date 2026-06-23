import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';

import { TodoItem, TodoService } from '../todo';

@Component({
  selector: 'app-todo-list',
  imports: [FormsModule],
  templateUrl: './todo-list.html',
  styleUrl: './todo-list.scss',
})
export class TodoList implements OnInit {
  private readonly todoService = inject(TodoService);

  readonly todos = signal<TodoItem[]>([]);
  newTitle = '';

  ngOnInit(): void {
    this.refresh();
  }

  refresh(): void {
    this.todoService.getAll().subscribe((todos) => this.todos.set(todos));
  }

  add(): void {
    const title = this.newTitle.trim();
    if (!title) return;

    this.todoService.create(title).subscribe(() => {
      this.newTitle = '';
      this.refresh();
    });
  }

  toggleDone(todo: TodoItem): void {
    this.todoService.update(todo.id, todo.title, !todo.isDone).subscribe(() => this.refresh());
  }

  remove(todo: TodoItem): void {
    this.todoService.delete(todo.id).subscribe(() => this.refresh());
  }
}

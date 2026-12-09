using AN.MediatR.Extensions.Microsoft.DependencyInjection.Tests;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using System.Reflection.PortableExecutable;
using AN.MediatR.Tests.MicrosoftExtensionsDI;

namespace AN.MediatR.Tests
{
    public class GenericRequestHandlerTests : BaseGenericRequestHandlerTests
    {

        [Theory]
        [InlineData(9, 3, 3)]
        [InlineData(10, 4, 4)]
        [InlineData(1, 1, 1)]
        [InlineData(50, 3, 3)]
        public void ShouldResolveAllCombinationsOfGenericHandler(int numberOfClasses, int numberOfInterfaces, int numberOfTypeParameters)
        {
            var services = new ServiceCollection();

            var dynamicAssembly = GenerateCombinationsTestAssembly(numberOfClasses, numberOfInterfaces, numberOfTypeParameters);

            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssemblies(dynamicAssembly);
                cfg.RegisterGenericHandlers = true;
            });

            var provider = services.BuildServiceProvider();

            var dynamicRequestType = dynamicAssembly.GetType("DynamicRequest")!;

            int expectedCombinations = CalculateTotalCombinations(numberOfClasses, numberOfInterfaces, numberOfTypeParameters);

            var testClasses = Enumerable.Range(1, numberOfClasses)
                .Select(i => dynamicAssembly.GetType($"TestClass{i}")!)
                .ToArray();

            var combinations = GenerateCombinations(testClasses, numberOfInterfaces);          

            foreach (var combination in combinations)
            {
                var concreteRequestType = dynamicRequestType.MakeGenericType(combination);
                var requestHandlerInterface = typeof(IRequestHandler<>).MakeGenericType(concreteRequestType);

                var handler = provider.GetService(requestHandlerInterface);
                handler.ShouldNotBeNull($"Handler for {concreteRequestType} should not be null");
            }            
        }

        [Theory]
        [InlineData(9, 3, 3)]
        [InlineData(10, 4, 4)]
        [InlineData(1, 1, 1)]
        [InlineData(50, 3, 3)]
        public void ShouldRegisterTheCorrectAmountOfHandlers(int numberOfClasses, int numberOfInterfaces, int numberOfTypeParameters)
        {  
            var dynamicAssembly = GenerateCombinationsTestAssembly(numberOfClasses, numberOfInterfaces, numberOfTypeParameters);          
            int expectedCombinations = CalculateTotalCombinations(numberOfClasses, numberOfInterfaces, numberOfTypeParameters);
            var testClasses = Enumerable.Range(1, numberOfClasses)
               .Select(i => dynamicAssembly.GetType($"TestClass{i}")!)
               .ToArray();
            var combinations = GenerateCombinations(testClasses, numberOfInterfaces);
            combinations.Count.ShouldBe(expectedCombinations, $"Should have tested all {expectedCombinations} combinations");
        }

        [Theory]
        [InlineData(9, 3, 3)]
        [InlineData(10, 4, 4)]
        [InlineData(1, 1, 1)]
        [InlineData(50, 3, 3)]
        public void ShouldNotRegisterDuplicateHandlers(int numberOfClasses, int numberOfInterfaces, int numberOfTypeParameters)
        {
            var dynamicAssembly = GenerateCombinationsTestAssembly(numberOfClasses, numberOfInterfaces, numberOfTypeParameters);
            int expectedCombinations = CalculateTotalCombinations(numberOfClasses, numberOfInterfaces, numberOfTypeParameters);
            var testClasses = Enumerable.Range(1, numberOfClasses)
               .Select(i => dynamicAssembly.GetType($"TestClass{i}")!)
               .ToArray();
            var combinations = GenerateCombinations(testClasses, numberOfInterfaces);
            var hasDuplicates = combinations
              .Select(x => string.Join(", ", x.Select(y => y.Name)))
              .GroupBy(x => x)
              .Any(g => g.Count() > 1);

            hasDuplicates.ShouldBeFalse();
        }

        [Fact]
        public void ShouldThrowExceptionWhenTypesClosingExceedsMaximum()
        {
            IServiceCollection services = new ServiceCollection();
            services.AddSingleton(new Logger());

            var assembly = GenerateTypesClosingExceedsMaximumAssembly();

            Should.Throw<ArgumentException>(() =>
            {
                services.AddMediatR(cfg =>
                {
                    cfg.RegisterServicesFromAssembly(assembly);
                    cfg.RegisterGenericHandlers = true;
                });
            })
            .Message.ShouldContain("One of the generic type parameter's count of types that can close exceeds the maximum length allowed");
        }

        [Fact]
        public void ShouldThrowExceptionWhenGenericHandlerRegistrationsExceedsMaximum()
        {
            IServiceCollection services = new ServiceCollection();
            services.AddSingleton(new Logger());

            var assembly = GenerateHandlerRegistrationsExceedsMaximumAssembly();

            Should.Throw<ArgumentException>(() =>
            {
                services.AddMediatR(cfg =>
                {
                    cfg.RegisterServicesFromAssembly(assembly);
                    cfg.RegisterGenericHandlers = true;
                });
            })
            .Message.ShouldContain("The total number of generic type registrations exceeds the maximum allowed");
        }

        [Fact]
        public void ShouldRegisterGenericHandlersWhenRegistrationsLimitIsDisabled()
        {
            IServiceCollection services = new ServiceCollection();

            var assembly = GenerateCombinationsTestAssembly(3, 2, 2);

            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssembly(assembly);
                cfg.RegisterGenericHandlers = true;
                cfg.MaxGenericTypeRegistrations = 0;
            });

            ShouldResolveGenericHandler(services.BuildServiceProvider(), assembly);
        }

        [Fact]
        public void ShouldEnforceRegistrationsLimitWhenTypeParametersLimitIsDisabled()
        {
            IServiceCollection services = new ServiceCollection();

            var assembly = GenerateCombinationsTestAssembly(3, 2, 2);

            Should.Throw<ArgumentException>(() =>
            {
                services.AddMediatR(cfg =>
                {
                    cfg.RegisterServicesFromAssembly(assembly);
                    cfg.RegisterGenericHandlers = true;
                    cfg.MaxGenericTypeParameters = 0;
                    cfg.MaxGenericTypeRegistrations = 1;
                });
            })
            .Message.ShouldContain("The total number of generic type registrations exceeds the maximum allowed");
        }

        [Fact]
        public void ShouldRegisterGenericHandlersWhenRegistrationTimeoutIsDisabled()
        {
            IServiceCollection services = new ServiceCollection();

            var assembly = GenerateCombinationsTestAssembly(3, 2, 2);

            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssembly(assembly);
                cfg.RegisterGenericHandlers = true;
                cfg.RegistrationTimeout = 0;
            });

            ShouldResolveGenericHandler(services.BuildServiceProvider(), assembly);
        }

        private void ShouldResolveGenericHandler(IServiceProvider provider, System.Reflection.Assembly assembly)
        {
            var testClasses = Enumerable.Range(1, 3)
                .Select(i => assembly.GetType($"TestClass{i}")!)
                .ToArray();
            var requestType = assembly.GetType("DynamicRequest")!;
            var concreteRequestType = requestType.MakeGenericType(GenerateCombinations(testClasses, 2).First());
            var requestHandlerInterface = typeof(IRequestHandler<>).MakeGenericType(concreteRequestType);

            provider.GetService(requestHandlerInterface).ShouldNotBeNull($"Handler for {concreteRequestType} should not be null");
        }

        [Fact]
        public void ShouldThrowExceptionWhenGenericTypeParametersExceedsMaximum()
        {
            IServiceCollection services = new ServiceCollection();
            services.AddSingleton(new Logger());

            var assembly = GenerateGenericTypeParametersExceedsMaximumAssembly();

            Should.Throw<ArgumentException>(() =>
            {
                services.AddMediatR(cfg =>
                {
                    cfg.RegisterServicesFromAssembly(assembly);
                    cfg.RegisterGenericHandlers = true;
                });
            })
            .Message.ShouldContain("The number of generic type parameters exceeds the maximum allowed");
        }

        [Fact]
        public void ShouldNotLetLimitsSetOnAnotherThreadReplaceTheOnesOfTheCurrentRegistration()
        {
            var limits = new MediatRServiceConfiguration { MaxTypesClosing = 1 };
            var typesThatCanClose = new List<List<Type>> { new List<Type> { typeof(int), typeof(string) } };

            // What AddMediatR does first: it stores the limits that its scan reads afterwards.
            AN.MediatR.Registration.ServiceRegistrar.SetGenericRequestHandlerRegistrationLimitations(limits);

            // Another container being configured at the same time, with the default limits.
            var otherRegistration = new Thread(() =>
                AN.MediatR.Registration.ServiceRegistrar.SetGenericRequestHandlerRegistrationLimitations(new MediatRServiceConfiguration()));
            otherRegistration.Start();
            otherRegistration.Join();

            Should.Throw<ArgumentException>(() =>
                AN.MediatR.Registration.ServiceRegistrar.GenerateCombinations(typeof(List<>), typesThatCanClose))
                .Message.ShouldContain("exceeds the maximum length allowed (1)");
        }

        [Fact]
        public void ShouldThrowExceptionWhenTimeoutOccurs()
        {
            IServiceCollection services = new ServiceCollection();
            services.AddSingleton(new Logger());

            var assembly = GenerateTimeoutOccursAssembly();

            Should.Throw<TimeoutException>(() =>
            {
                services.AddMediatR(cfg =>
                {
                    cfg.MaxGenericTypeParameters = 0;
                    cfg.MaxGenericTypeRegistrations = 0;
                    cfg.MaxTypesClosing = 0;
                    cfg.RegistrationTimeout = 1000;
                    cfg.RegisterGenericHandlers = true;
                    cfg.RegisterServicesFromAssembly(assembly);
                });
            })
            .Message.ShouldBe("The generic handler registration process timed out.");
        }

        [Fact]
        public void ShouldNotRegisterGenericHandlersWhenOptingOut()
        {
            IServiceCollection services = new ServiceCollection();
            services.AddSingleton(new Logger());

            var assembly = GenerateOptOutAssembly();
            services.AddMediatR(cfg =>
            {
                //opt out flag set
                cfg.RegisterGenericHandlers = false;
                cfg.RegisterServicesFromAssembly(assembly);
            });

            var provider = services.BuildServiceProvider();
            var testClasses = Enumerable.Range(1, 2)
                .Select(i => assembly.GetType($"TestClass{i}")!)
                .ToArray();
            var requestType = assembly.GetType("OptOutRequest")!;
            var combinations = GenerateCombinations(testClasses, 2);

            var concreteRequestType = requestType.MakeGenericType(combinations.First());
            var requestHandlerInterface = typeof(IRequestHandler<>).MakeGenericType(concreteRequestType);

            var handler = provider.GetService(requestHandlerInterface);
            handler.ShouldBeNull($"Handler for {concreteRequestType} should be null");


        }
    }
}
